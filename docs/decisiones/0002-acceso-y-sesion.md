# ADR 0002 — Acceso, autorización y sesión

Estado: aceptada e implementada en fase 01. Fecha: 2026-12-07.

Se usa PBKDF2-SHA256 de .NET con 600.000 iteraciones, sal aleatoria individual y
comparación constante. El formato es versionado. El asistente exige contraseña
elegida por el operador, sin una cuenta de demostración con clave compartida.
DPAPI CurrentUser protege futuros secretos de integración en Windows.

La sesión no se serializa. Marca de seguridad y permisos se revalidan en los
casos de uso. La marca cambia ante contraseña nueva o desactivación. El contador
de fallos de acceso se guarda bajo bloqueo transaccional; el cálculo del hash se
hace antes para no bloquear la base durante la derivación.

Las cuentas tienen un rol de un catálogo estable y permisos por acción. La
asignación inicial está en la migración 1. La UI solo presenta lo permitido y no
sustituye el control del servicio. No existe todavía editor de permisos ni reset
de contraseña ajena. Se conserva al menos un administrador activo.

El tiempo de inactividad es monotónico, inyectable para pruebas, y no depende de
la hora civil. Windows puede disparar un bloqueo explícito. La seguridad local
depende también del acceso al perfil de Windows y al archivo SQLite.

Código: `PosService.cs`, `Access.cs`, `Pbkdf2PasswordHasher.cs`,
`WindowsSecretStore.cs` y `MainWindow.xaml.cs`. Evidencia: `FoundationTests.cs`.
