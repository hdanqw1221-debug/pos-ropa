# ADR 0001 — Plataforma y persistencia local

Estado: aceptada e implementada en fase 01. Fecha: 2026-12-07.

Se parte de Windows y de un equipo sin código previo. Se elige C# 14, WPF sobre
.NET 10 LTS, SDK 10.0.400 disponible, y Microsoft.Data.Sqlite 10.0.15. Se fijan
las dependencias y sus archivos de bloqueo para poder repetir la restauración.
.NET 10 LTS y la limitación de WPF a Windows se confirmaron en las fuentes oficiales:

- [Política de soporte](https://dotnet.microsoft.com/en-us/platform/support/policy).
- [WPF](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/).
- [Paquete Microsoft.Data.Sqlite 10.0.15](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.15).

La base local usa WAL, claves foráneas por conexión y transacciones cortas con
bloqueo de escritor anticipado. Migraciones SQL incrustadas y SHA256 permiten
verificar el esquema y ensayar actualización v1→v2. Ubicación normal: LocalAppData,
separada de binarios. La aplicación no necesita permisos de administrador Windows.

WPF no es multiplataforma. No se comparte SQLite por SMB; el modo varias cajas
requiere el servicio central implementado en fase 11 (ADR0005). Estas decisiones están en
`SqlitePosStore.cs`, los proyectos y `App.xaml.cs`.
