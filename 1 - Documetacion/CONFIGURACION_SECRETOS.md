# Configuración de secretos por variables de entorno

Los secretos ya **no** viven en `appsettings.json`. La aplicación los toma de variables de
entorno, que ASP.NET Core lee automáticamente y que tienen prioridad sobre los archivos
`appsettings*.json`.

El separador de niveles es **doble guion bajo** (`__`), porque `:` no es válido en nombres de
variables en todos los sistemas. Es decir, `Encryption:Key` en JSON se llama `Encryption__Key`
como variable de entorno.

## Variables requeridas

| Variable | Reemplaza a | Notas |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | `ConnectionStrings:DefaultConnection` | Cadena completa de SQL Server (`eBD_SPD` en somee.com). |
| `EmailSettings__Password` | `EmailSettings:Password` | Contraseña SMTP de Hostinger. |
| `Encryption__Key` | `Encryption:Key` | Clave AES-256. **Ver la advertencia de abajo.** |
| `Encryption__IV` | `Encryption:IV` | IV de 16 bytes. **Ver la advertencia de abajo.** |

El resto de la configuración (`EmailSettings:SmtpHost`, `KpiSync:*`, `Logging`, etc.) no es
secreta y sigue en `appsettings.json`.

## Tasas de cambio (job automático, script 020)

Opcionales: sin ellas la aplicación arranca igual y el job queda apagado. Detalle en `TASAS_CAMBIO.md`, sección 10.

| Variable | Reemplaza a | Notas |
|---|---|---|
| `TasasCambio__Bch__ApiKey` | `TasasCambio:Bch:ApiKey` | Clave de suscripción del API del BCH. **Secreto.** Si falta, el API queda deshabilitado y el job usa el Excel del BCH. |
| `TasasCambio__Disparador__Token` | `TasasCambio:Disparador:Token` | Token del endpoint `/internal/jobs/tasas-cambio/ejecutar` (encabezado `X-Job-Token`); el mismo valor del secreto `TASAS_JOB_TOKEN` de GitHub. **Secreto.** Si falta, el endpoint responde 404. |
| `TasasCambio__Habilitado` | `TasasCambio:Habilitado` | `true` / `false`. No es secreto, pero depende del entorno: `false` en `appsettings.json` y en `appsettings.Development.json`; se pone en `true` solo en el servidor, después de aplicar el script 020. |

Ninguna de las dos claves va en `appsettings*.json` (ni vacía): en el repositorio no existen.

## `Seguridad:ForzarHttps`

No es un secreto, pero sí depende del entorno. Controla `UseHttpsRedirection()` y `UseHsts()`:

- **`true`** (valor por defecto en `appsettings.json`): comportamiento normal, todo HTTP
  redirige a HTTPS.
- **`false`**: lo que hay hoy en producción. Somee **no tiene TLS activo** en
  `siptecnologia.somee.com` —el puerto 443 acepta la conexión pero el handshake falla—, así
  que forzar HTTPS devuelve 307 hacia una URL muerta y deja el portal inaccesible.

Cuando Somee tenga certificado, poner el flag en `true` en el `appsettings.Production.json`
del servidor y reiniciar. No hace falta recompilar ni volver a desplegar.

Si falta la cadena de conexión o las claves de cifrado, la aplicación **no arranca** y dice cuál
falta. Es deliberado: antes existía un valor por defecto que dejaba la app funcionando con la
clave equivocada.

> ⚠️ **La clave de cifrado no se puede cambiar a voluntad.** `EncryptionService` cifra con
> AES-256 las contraseñas SMTP guardadas en la base. Si `Encryption__Key` o `Encryption__IV`
> no son **exactamente** las que se usaron al cifrarlas, `Decrypt()` devuelve basura y esas
> contraseñas se vuelven irrecuperables. Para rotarlas hay que descifrar con la clave vieja y
> volver a cifrar con la nueva, en ese orden.

## Desarrollo local (Windows / PowerShell)

Hay dos formas. La recomendada es **user-secrets**, porque no depende de reabrir consolas.

### Opción A — user-secrets (recomendada)

El `.csproj` ya declara un `UserSecretsId`. Los valores se guardan en
`%APPDATA%\Microsoft\UserSecrets\<id>\secrets.json`, fuera del repositorio, y ASP.NET Core
los carga automáticamente cuando el entorno es `Development`:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<cadena>"
dotnet user-secrets set "EmailSettings:Password" "<contraseña>"
dotnet user-secrets set "Encryption:Key" "<clave>"
dotnet user-secrets set "Encryption:IV" "<iv>"
```

Ojo con el separador: aquí va `:` como en el JSON, no el `__` de las variables de entorno.
Para ver qué claves hay guardadas, `dotnet user-secrets list`; muestra también los valores, así
que no se debe pegar su salida en ningún documento.

Como solo se cargan en `Development`, producción no se ve afectada: el servidor sigue con
las variables de entorno declaradas en su `web.config`.

### Opción B — variables de entorno

Definir las variables a nivel de usuario, una sola vez. Se toman en la siguiente sesión de
terminal (hay que reabrir la consola o el editor: una variable recién creada no la ve
ningún proceso que ya estuviera corriendo):

```powershell
[Environment]::SetEnvironmentVariable('ConnectionStrings__DefaultConnection', '<cadena>', 'User')
[Environment]::SetEnvironmentVariable('EmailSettings__Password', '<contraseña>', 'User')
[Environment]::SetEnvironmentVariable('Encryption__Key', '<clave>', 'User')
[Environment]::SetEnvironmentVariable('Encryption__IV', '<iv>', 'User')
```

Las de tasas de cambio solo hacen falta para probar el job en local (no contra la base real):
`TasasCambio__Bch__ApiKey` y `TasasCambio__Disparador__Token`, de la misma forma, o con
`dotnet user-secrets set "TasasCambio:Bch:ApiKey" "<clave del API del BCH>"`.

Para verificar que quedaron cargadas:

```powershell
Get-ChildItem Env: | Where-Object Name -match 'ConnectionStrings__|EmailSettings__|Encryption__|TasasCambio__'
```

No conviene guardar estos valores en un archivo dentro del repositorio: la carpeta está
sincronizada con OneDrive, así que cualquier archivo con secretos termina replicado en la nube.

## Producción (Somee / IIS)

En IIS las variables se declaran en el `web.config`, dentro del nodo `aspNetCore` que genera
el publish:

```xml
<aspNetCore processPath="dotnet" arguments=".\eGestion360Web.dll" stdoutLogEnabled="false" stdoutLogFile=".\logs\stdout" hostingModel="inprocess">
  <environmentVariables>
    <environmentVariable name="ConnectionStrings__DefaultConnection" value="<cadena>" />
    <environmentVariable name="EmailSettings__Password" value="<contraseña>" />
    <environmentVariable name="Encryption__Key" value="<clave>" />
    <environmentVariable name="Encryption__IV" value="<iv>" />
    <!-- Tasas de cambio (opcionales; ver TASAS_CAMBIO.md) -->
    <environmentVariable name="TasasCambio__Bch__ApiKey" value="<clave del API del BCH>" />
    <environmentVariable name="TasasCambio__Disparador__Token" value="<token largo y aleatorio>" />
    <environmentVariable name="TasasCambio__Habilitado" value="true" />
  </environmentVariables>
</aspNetCore>
```

Ese `web.config` se edita **en el servidor**, nunca en el repositorio. Ojo con los despliegues:
cada `dotnet publish` genera un `web.config` limpio, así que al subir por FTP hay que **excluirlo**
para no pisar el que tiene las variables, o volver a agregarlas después de subir.

Alternativa si resulta más cómodo: subir una sola vez por FTP un `appsettings.Production.json`
con esos cuatro valores. El servidor lo carga automáticamente porque, sin `ASPNETCORE_ENVIRONMENT`
definida, el entorno es `Production`. Ese archivo está en `.gitignore` y no se sube al repo.

## Pendiente: rotar las credenciales

Las credenciales estuvieron versionadas en `appsettings.json` y en scripts y documentos del
repositorio, así que **siguen visibles en el historial de git**. Sacarlas de los archivos actuales no
las borra de los commits anteriores. Para cerrar el tema del todo hay que cambiarlas en origen:

- contraseña del usuario de la base de datos, en el panel de somee.com;
- contraseña de la casilla `egaray@siptecnologia.xyz` en Hostinger;
- `Encryption__Key` / `Encryption__IV` sólo con el procedimiento de recifrado descrito arriba.

## Prueba que vigila los archivos

`eGestion360Web.Tests/Arquitectura/SecretosEnArchivosTests.cs` falla si un archivo del repositorio vuelve
a llevar una contraseña escrita (cadena de conexión, variable de consola, `sqlcmd -P`, `appsettings*.json`,
tabla de usuarios, script SQL) o una clave de cifrado. El aviso dice archivo, línea y regla, nunca el valor.
Si falla, saca el valor del archivo. La prueba reconoce formas conocidas: no reemplaza revisar lo que se
va a commitear.

## Casilla de notificaciones (2026-08-30)

El correo del sistema pasó a la casilla de Somee. Los valores no secretos ya están en
`appsettings.json`:

| Dato | Valor |
|---|---|
| Remitente / usuario SMTP | `notificaciones@siptecnologia.somee.com` |
| Servidor | `mail.siptecnologia.somee.com` |
| Puerto | `465` (SSL implícito; `587` STARTTLS como alternativa) |

La contraseña va en `EmailSettings__Password` y, cifrada con AES, en la columna `PasswordHash`
de `dbo.EmailConfigurations` (ver `2 - Script SQL/011_configurar_correo_notificaciones.sql`).

`Encryption__Key` y `Encryption__IV` **no existían** hasta esa fecha: se generaron entonces y
quedaron en los *user-secrets* del proyecto para desarrollo local. Como no había ninguna
contraseña cifrada en la base todavía, generarlas no rompió nada; a partir de ahora sí aplica
la advertencia de recifrado de más arriba. Para producción hay que copiar esos dos valores al
`web.config` (o al `appsettings.Production.json`) del servidor.
