using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Server;

/// <summary>Contrato OpenAPI reproducible a partir de las rutas y los DTO públicos realmente registrados.</summary>
internal sealed class OpenApiDocument
{
    private readonly Dictionary<string, object> _schemas = [];
    private readonly NullabilityInfoContext _nullability = new();

    public static string Create(WebApplication app)
    {
        var document = new OpenApiDocument();
        var paths = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var endpoint in ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>())
        {
            var route = endpoint.RoutePattern.RawText!;
            foreach (var parameter in endpoint.RoutePattern.Parameters)
                route = route.Replace("{" + parameter.Name + ":guid}", "{" + parameter.Name + "}", StringComparison.Ordinal);
            var methods = paths.TryGetValue(route, out var existing) ? (Dictionary<string, object>)existing : new Dictionary<string, object>();
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var responses = new Dictionary<string, object>();
                var responseType = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().FirstOrDefault(item => item.StatusCode == 200)?.Type;
                if (route == "/api/login") responseType = typeof(ServerLoginResponse);
                else if (route.StartsWith("/api/operations/", StringComparison.Ordinal)) responseType = typeof(OperationStatus);
                else if (route == "/api/balances") responseType = typeof(BalanceRecord);
                responses["200"] = new { description = "Resultado. Operación o saldo inexistente puede devolver null.", content = new Dictionary<string, object> { ["application/json"] = new { schema = responseType is null || responseType == typeof(void) ? new { type = "object" } : document.Schema(responseType) } } };
                foreach (var status in new[] { 400, 401, 403, 404, 409, 426, 429, 500, 503 })
                    responses[status.ToString()] = new { description = status == 409 ? "Conflicto de negocio o versión; no se confirma la escritura." : "Error de validación, autorización, transporte o servidor.", content = new Dictionary<string, object> { ["application/json"] = new { schema = document.Schema(typeof(ServerError)) } } };
                var operation = new Dictionary<string, object>
                {
                    ["operationId"] = method.ToLowerInvariant() + route.Replace("/", "_").Replace("{", "").Replace("}", ""),
                    ["responses"] = responses,
                    ["security"] = route is "/api/login" or "/health" or "/openapi.json" ? Array.Empty<object>() : new object[] { new Dictionary<string, object> { ["bearer"] = Array.Empty<string>() } }
                };
                var accepts = endpoint.Metadata.GetMetadata<IAcceptsMetadata>();
                if (accepts?.RequestType is Type requestType)
                    operation["requestBody"] = new { required = true, content = new Dictionary<string, object> { ["application/json"] = new { schema = document.Schema(requestType) } } };
                var parameters = endpoint.RoutePattern.Parameters.Select(parameter => new Dictionary<string, object>
                { ["name"] = parameter.Name, ["in"] = "path", ["required"] = true, ["schema"] = new { type = "string", format = "uuid" } }).ToList();
                if (route == "/api/catalog")
                {
                    parameters.Add(new() { ["name"] = "query", ["in"] = "query", ["schema"] = new { type = "string" } });
                    parameters.Add(new() { ["name"] = "includeArchived", ["in"] = "query", ["schema"] = new { type = "boolean", @default = false } });
                }
                if (route == "/api/balances") parameters.Add(new() { ["name"] = "code", ["in"] = "query", ["required"] = true, ["schema"] = new { type = "string" } });
                if (route == "/api/inventory/ledger")
                {
                    parameters.Add(new() { ["name"] = "variantId", ["in"] = "query", ["schema"] = new { type = "string", format = "uuid" } });
                    parameters.Add(new() { ["name"] = "locationId", ["in"] = "query", ["schema"] = new { type = "string", format = "uuid" } });
                }
                if (parameters.Count > 0) operation["parameters"] = parameters;
                methods[method.ToLowerInvariant()] = operation;
            }
            paths[route] = methods;
        }
        return JsonSerializer.Serialize(new
        {
            openapi = "3.0.3",
            info = new { title = "POS Ropa API central", version = typeof(OpenApiDocument).Assembly.GetName().Version?.ToString(3) ?? "development", description = "Casos de uso finitos. Importes *Minor en enteros de unidad menor; *Micros en millonésimas de unidad menor. OperationId estable en cada escritura. Los enums se envían como enteros; x-enumNames muestra sus nombres. No existe endpoint Setup ni SQL remoto." },
            servers = new[] { new { url = "https://localhost:7443", description = "Sustituir por el servidor y certificado de la tienda." } },
            paths,
            components = new { securitySchemes = new { bearer = new { type = "http", scheme = "bearer", description = "Token opaco en memoria, máximo ocho horas e inactividad según tienda. Login requiere terminal registrada y asignada." } }, schemas = document._schemas }
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private object Schema(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is Type inner) return new { allOf = new[] { Schema(inner) }, nullable = true };
        if (type == typeof(string) || type == typeof(char)) return new { type = "string" };
        if (type == typeof(Guid)) return new { type = "string", format = "uuid" };
        if (type == typeof(DateOnly)) return new { type = "string", format = "date" };
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return new { type = "string", format = "date-time" };
        if (type == typeof(bool)) return new { type = "boolean" };
        if (type == typeof(byte) || type == typeof(short) || type == typeof(int)) return new { type = "integer", format = "int32" };
        if (type == typeof(long)) return new { type = "integer", format = "int64" };
        if (type == typeof(decimal) || type == typeof(float) || type == typeof(double)) return new { type = "number", format = "decimal" };
        if (type.IsEnum)
        {
            var schema = new Dictionary<string, object> { ["type"] = "integer", ["enum"] = Enum.GetValues(type).Cast<object>().Select(Convert.ToInt32).ToArray(), ["x-enumNames"] = Enum.GetNames(type) };
            _schemas.TryAdd(type.Name, schema); return Reference(type.Name);
        }
        var dictionary = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType &&
            item.GetGenericTypeDefinition() is var generic && (generic == typeof(IDictionary<,>) || generic == typeof(IReadOnlyDictionary<,>)));
        if (dictionary is not null) return new { type = "object", additionalProperties = Schema(dictionary.GetGenericArguments()[1]) };
        if (type.IsArray) return new { type = "array", items = Schema(type.GetElementType()!) };
        var enumerable = type.GetInterfaces().Append(type).FirstOrDefault(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable is not null && typeof(IEnumerable).IsAssignableFrom(type)) return new { type = "array", items = Schema(enumerable.GetGenericArguments()[0]) };
        if (type == typeof(object)) return new { type = "object" };
        var name = type.Name;
        if (_schemas.ContainsKey(name)) return Reference(name);
        var definition = new Dictionary<string, object> { ["type"] = "object" }; _schemas.Add(name, definition);
        var properties = new Dictionary<string, object>(); var required = new List<string>();
        var constructor = type.GetConstructors().OrderByDescending(item => item.GetParameters().Length).FirstOrDefault();
        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(item => item.CanRead))
        {
            var key = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            var nullable = _nullability.Create(property).ReadState == NullabilityState.Nullable || Nullable.GetUnderlyingType(property.PropertyType) is not null;
            var schema = Schema(property.PropertyType);
            properties[key] = nullable ? new { allOf = new[] { schema }, nullable = true } : schema;
            var argument = constructor?.GetParameters().FirstOrDefault(parameter => parameter.Name!.Equals(property.Name, StringComparison.OrdinalIgnoreCase));
            if (!nullable && argument is { HasDefaultValue: false }) required.Add(key);
        }
        definition["properties"] = properties;
        if (required.Count > 0) definition["required"] = required;
        return Reference(name);
    }
    private static object Reference(string name) => new Dictionary<string, string> { ["$ref"] = "#/components/schemas/" + name };
}
