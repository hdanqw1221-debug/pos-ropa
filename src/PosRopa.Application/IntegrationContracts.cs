using PosRopa.Domain;

namespace PosRopa.Application;

/// <summary>Adaptador de autorización y reversión idempotentes. La implementación debe consultar por la misma clave.</summary>
/// <remarks>No recibe ni devuelve PAN, CVV, credenciales o tokens de tarjeta. Una excepción después de enviar implica incertidumbre.</remarks>
public interface IIntegratedPaymentProvider
{
    string Name { get; }
    bool IsSimulation { get; }
    ProviderResult Authorize(IntegratedAuthorization request);
    ProviderResult Query(Guid operationId);
    ProviderResult Reverse(IntegratedReversal request);
}

/// <summary>Puerto fiscal sin afirmar cumplimiento de un país. Una corrección usa otra clave y versión del documento.</summary>
public interface IFiscalProvider
{
    string Name { get; }
    bool IsSimulation { get; }
    ProviderResult Submit(FiscalProviderRequest request);
    ProviderResult Query(Guid operationId);
}
