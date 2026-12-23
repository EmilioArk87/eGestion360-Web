# Flujo de Autenticación — eGestion360

## Páginas involucradas

| Página | Ruta URL | Archivo |
|--------|----------|---------|
| Login | `/Login` | `Pages/Login.cshtml.cs` |
| Olvidé mi contraseña | `/ForgotPassword` | `Pages/ForgotPassword.cshtml.cs` |
| Restablecer contraseña | `/ResetPassword` | `Pages/ResetPassword.cshtml.cs` |
| Cambiar contraseña | `/ChangePassword` | `Pages/ChangePassword.cshtml.cs` |
| Menú principal | `/MainMenu` | `Pages/MainMenu.cshtml.cs` |
| Gestión de usuarios | `/UserManagement` | `Pages/UserManagement.cshtml.cs` |
| Aviso de registro cerrado | `/Register` | `Pages/Register.cshtml.cs` |

No hay registro público: `/Register` solo informa, sin formulario. Las cuentas se crean por invitación o desde la
administración.

---

## 1. Flujo de Login

```
Usuario accede a cualquier página protegida
        │
        ▼
¿Tiene sesión activa? (Session["UserId"] != null)
   ├── SÍ → redirige a /MainMenu
   └── NO → muestra formulario de Login
              │
              ▼
       Ingresa usuario/email + contraseña
              │
              ▼
   Busca en tabla `usuarios` donde:
   (Username == input OR Email == input) AND IsActive == true
              │
        ¿Encontrado?
   ├── NO → "Usuario o contraseña incorrectos"
   └── SÍ → verifica contraseña:
              │
        ¿Password empieza con "$2"?
        ├── SÍ (BCrypt) → BCrypt.Verify()
        └── NO → se rechaza (mismo mensaje que una clave errónea)
                 y se registra un aviso en el log
              │
        ¿Contraseña válida?
   ├── NO → "Usuario o contraseña incorrectos"
   └── SÍ → guarda en sesión:
              Session["UserId"]   = user.Id
              Session["Username"] = user.Username
              Session["Email"]    = user.Email
              │
              ▼
         Redirige a /MainMenu
```

### Campos del formulario de Login

| Campo | Tipo | Validación |
|-------|------|------------|
| Usuario | Text | Requerido. Acepta `Username` o `Email` |
| Contraseña | Password | Requerida |

### Comportamiento de sesión

- Sesión almacenada en servidor (ASP.NET Core Session).
- Al cerrar el navegador, la sesión expira según configuración en `Program.cs`.
- Todas las páginas protegidas verifican `Session["UserId"]` via `AuthHelper.IsAuthenticated()`.

### Solo contraseñas con BCrypt

Desde el paso F0.7 (2026-10-10) el login solo acepta contraseñas guardadas con BCrypt. Antes aceptaba las guardadas en
texto plano y las convertía en el mismo request; esa rama se quitó cuando se comprobó que ningún usuario tenía la
clave sin cifrar. Si apareciera una, el login la rechaza con el mismo mensaje que una clave errónea y un administrador
le asigna una nueva desde Admin > Usuarios.

### Solo usuarios vinculados a una persona

Desde el 2026-10-10 (script 021 y decisión de Emilio del mismo día) cada usuario entra como una persona:

- Después de comprobar la contraseña, el login exige que `Users.PersonaId` apunte a una persona viva y sin fusionar. Si
  no, no abre sesión y muestra «Tu usuario todavía no está vinculado a una persona. Pide al administrador que lo vincule
  para poder entrar.». Ese mensaje solo aparece con la clave correcta: con una equivocada, el mensaje es el de siempre.
- Con persona, la sesión guarda además `NombrePersona` (primer nombre y primer apellido, `NombresPersona.Corto`). La
  barra superior, la bienvenida del menú y la del inicio muestran ese nombre con `AuthHelper.NombreVisible`; el nombre de
  usuario sigue en el menú desplegable y es el que se guarda en la auditoría.
- Nadie puede quitar la persona de su propio usuario (se quedaría fuera). Al fusionar dos fichas de persona, los usuarios
  de la sobrante pasan a la principal.
- La regla aplica al iniciar sesión: una sesión abierta antes de quitar la persona sigue hasta que expire o se cierre.
- Vincular se hace en Gestión de usuarios (ver [Vistas/Admin_Usuarios.md](Vistas/Admin_Usuarios.md)).

---

## 2. Flujo de Recuperación de Contraseña

```
/ForgotPassword
   Usuario ingresa su email
        │
        ▼
   Genera código de 6 dígitos con el generador criptográfico (PasswordResetService)
   Como máximo 3 códigos por usuario cada 15 minutos
   Registra en tabla `PasswordResetCodes` con:
   - Email, código, IP del cliente, fecha expiración
        │
        ▼
   Envía email con código (EmailService)
        │
   (La respuesta es siempre la misma, "Revisa tu correo":
    exista o no el email y salga o no el envío)
        │
        ▼
/ResetPassword
   Usuario ingresa: email + código de 6 dígitos + nueva contraseña
        │
        ▼
   Valida código: vigente, no usado, coincide con email
   Al quinto intento fallido: se anulan los códigos del usuario y durante
   15 minutos no se le emite ni se le acepta ninguno
        │
        ▼
   Actualiza contraseña con BCrypt hash
   Marca código como usado
   Envía email de confirmación al usuario
        │
        ▼
   Ofrece ir a /Login
```

### Límites de intentos

Los lleva `Services/FrenoDeRestablecimiento.cs` por usuario (no por el correo escrito). La cuenta vive en la memoria del
sitio: al reiniciar se olvida, pero un código ya anulado sigue anulado en la base. Los códigos vencidos se borran en cada
solicitud de `/ForgotPassword`.

### Campos de ResetPassword

| Campo | Validación |
|-------|------------|
| Email | Formato email válido |
| Código de verificación | Exactamente 6 dígitos numéricos |
| Nueva contraseña | 6–100 caracteres |
| Confirmar contraseña | Debe coincidir con nueva contraseña |

---

## 3. Cambio de Contraseña (usuario autenticado)

Accesible desde `/ChangePassword` solo para usuarios con sesión activa.

- Requiere la contraseña actual para confirmar identidad.
- Aplica hash BCrypt a la nueva contraseña.
- No cierra la sesión al completar el cambio.

---

## 4. Gestión de Usuarios (administrador)

### Acceso

`/UserManagement` — Requiere sesión activa. Actualmente no hay diferenciación de roles en código; cualquier usuario autenticado puede acceder.

### Funcionalidades

- Ver lista de usuarios del sistema.
- Activar / desactivar usuarios (`IsActive`).
- Forzar cambio de contraseña en próximo login (`RequirePasswordChange`).
- Reset de contraseña de un usuario por parte del admin, con BCrypt (Admin > Usuarios). La página `/ResetAdmin`, que
  dejaba la clave del admin en texto plano, se retiró en el paso F0.7.

### Modelo de usuario (`tabla: usuarios`)

| Campo BD | Propiedad C# | Descripción |
|----------|-------------|-------------|
| `id` | `Id` | PK autoincremental |
| `username` | `Username` | Nombre de usuario (único, max 50) |
| `email` | `Email` | Correo electrónico (único, max 100) |
| `password` | `Password` | Hash BCrypt (max 500) |
| `created_at` | `CreatedAt` | Fecha de creación UTC |
| `is_active` | `IsActive` | Si puede iniciar sesión |
| `require_password_change` | `RequirePasswordChange` | Flag para forzar cambio |

> Ver detalle del mapeo de columnas en [USUARIOS_TABLE_MAPPING.md](USUARIOS_TABLE_MAPPING.md)

---

## 5. Protección de Páginas

Todas las páginas del módulo Flota y administración verifican autenticación al inicio del handler:

```csharp
if (!AuthHelper.IsAuthenticated(HttpContext))
    return RedirectToPage("/Login");
```

`AuthHelper.IsAuthenticated()` comprueba que `Session["UserId"]` no sea nulo ni vacío.

### Los módulos exigen empresa en la sesión

Las pantallas de los módulos operan sobre los datos de **una** empresa: la de `Session["EmpresaId"]`. Esa sesión la
llena el login solo si el usuario pertenece a una empresa; el administrador general (rol `admin`) no pertenece a
ninguna y entra sin `EmpresaId`, también cuando da soporte a un tenant.

Antes, cada pantalla de Flota caía en la empresa 1 (SIP) cuando la sesión no traía empresa, y el administrador general
terminaba viendo y registrando datos de SIP sin darse cuenta. Ya no hay empresa por defecto:

- `Services/EmpresaRequeridaPageFilter.cs` es un filtro global (registrado en `Program.cs` con los demás filtros globales).
  Antes de que corra cualquier handler de `/Flota/**`, `/Facturacion/**`, `/Catalogos/**`, `/Psicologia/**` o
  `/Reportes/**` (estas cuatro, desde F1.10b), una sesión sin empresa va a `/SinEmpresa`, que explica el motivo, y una
  sin sesión va a `/Login`. Cubre también las pantallas que se agreguen después en esas carpetas.
- Quedan fuera del filtro `/Flota/Catalogos/Personas/**`, que ya se bloquean solas con su propio mensaje
  (`PersonaPaginaBase.Entrar`), y `/Catalogos/Index` y `/Catalogos/TiposCambio/**`: las tasas oficiales son de la
  plataforma y su personal las administra sin empresa.
- `AuthHelper.GetEmpresaId(HttpContext) ?? 0` solo es seguro dentro de esas carpetas: `EmpresaRequeridaTests` falla si
  una pantalla lo usa fuera de ellas.
- Segunda barrera: el helper `GetIdEmpresa()` de cada página llama a `AuthHelper.GetEmpresaIdRequerida`, que lanza
  `InvalidOperationException` si la sesión no trae una empresa válida (mayor que 0) en lugar de devolver 1.
- Para trabajar con un módulo hay que entrar a una empresa (**Cambiar de sitio**). Personas del sistema y las demás
  pantallas de administración no pasan por este filtro.

### Cambiar la contraseña y cambiar de sitio

- «Cambiar contraseña» está en el menú de usuario. Al guardar por voluntad propia se vuelve al menú principal con el
  aviso; si el cambio era obligatorio, se pide entrar de nuevo con la clave nueva.
- `/SeleccionarContexto` está disponible aunque la empresa de la sesión esté suspendida o cancelada
  (`EstadoDelTenantMiddleware.RutasExentas`): quien tiene otra empresa pasa a ella sin cerrar la sesión.
- El personal de la plataforma que está dentro de una empresa y abre Soporte llega a `/SeleccionarContexto`: el soporte
  se da desde «Plataforma».

---

## 6. Servicios Involucrados

| Servicio | Interfaz | Responsabilidad |
|----------|----------|-----------------|
| `PasswordService` | `IPasswordService` | Hash BCrypt y verificación |
| `PasswordResetService` | `IPasswordResetService` | Generar, validar y marcar códigos de reset |
| `EmailService` | `IEmailService` | Envío de correos (código de reset, confirmación) |
| `AuthHelper` | — (clase estática) | Verificar sesión activa en cada página |
