# Desarrollo del POS Ropa

Aplicación de escritorio Windows con WPF y .NET 10. Lee README.md, docs/ESTADO.md
y el manual del módulo antes de modificarlo. El prompt original es especificación
conservada: no lo edites ni lo uses para sustituir una solicitud concreta del usuario.

## Compilación y validación

- Windows: `powershell -NoProfile -File scripts/verify.ps1 -IncludeUi -IncludeNetwork`.
- Comprobación sin recorrido WPF: `dotnet restore PosRopa.sln --locked-mode`,
  `dotnet build PosRopa.sln -c Release --no-restore` y
  `dotnet test tests/PosRopa.Tests/PosRopa.Tests.csproj -c Release --no-build`.
- WPF y la suite completa necesitan Windows. En un entorno Linux puedes editar,
  revisar y preparar cambios; utiliza el workflow Windows de GitHub para validar
  el escritorio. No declares aprobada una prueba que ese entorno no pueda ejecutar.
- No compiles sobre los binarios de una instancia abierta. Usa
  `--artifacts-path artifacts/dev` para aislar salidas locales.
- El instalador se genera con `scripts/build-installer.ps1`. Las pruebas de
  instalación usan un AppId independiente; nunca cierres ni desinstales la app del operador.

## Invariantes

- Importes en unidades menores enteras o decimal, sin cálculos monetarios double.
- Venta, stock, pagos, caja, auditoría y resultado idempotente se confirman juntos.
- Conserva OperationId y contenido al reintentar; consulta resultados inciertos.
- Revalida permisos y sucursal en casos de uso; oculta costos sin autorización.
- Impresión, cajón y terceros tienen estados separados. Una copia nunca cobra ni pulsa el cajón.
- No edites migraciones aplicadas. Agrega una migración nueva y prueba conservación de datos.
- Usa datos ficticios y directorios de ensayo. No subas bases, tokens, secretos,
  respaldos, diarios de proveedor ni registros del operador al repositorio.
- Actualiza contratos, manuales, trazabilidad y evidencia si cambia el comportamiento.

Los conectores de pagos/fiscalidad son simulados. Hardware, certificados de LAN
y proveedores concretos requieren su propia validación; no presentes simulación
como certificación física o fiscal.
