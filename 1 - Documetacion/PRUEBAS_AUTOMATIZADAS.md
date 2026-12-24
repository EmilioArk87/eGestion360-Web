# Pruebas automatizadas

Proyecto `eGestion360Web.Tests` (xUnit, .NET 10), en la carpeta del mismo nombre. Se excluye de la compilación
y de la publicación del sitio (`eGestion360Web.csproj`).

## Cómo correrlas

```bash
dotnet test eGestion360Web.Tests/eGestion360Web.Tests.csproj
```

Casi todas usan SQLite en memoria y no necesitan SQL Server, ni internet, ni secretos. Las de `SqlServer/` usan el SQL Server
de esta máquina (`localhost,1433`) y, si no responde, se omiten (ver más abajo). **Ninguna toca la base real.**

## Integración continua

`.github/workflows/ci.yml` corre en GitHub Actions en cada push a cualquier rama y en cada pull request (también se
puede lanzar a mano desde la pestaña *Actions*). En una máquina Windows, igual que producción:

1. Restaura los paquetes NuGet de la solución.
2. Compila el sitio en Debug y en Release.
3. Corre todas las pruebas de este proyecto.

Si un paso falla, la corrida queda en rojo en GitHub. Los resultados (`resultados.trx`) quedan como artefacto de la
corrida durante 14 días. No usa secretos: el flujo solo tiene permiso de lectura del repositorio.

Para reproducir la corrida en local, los mismos comandos:

```bash
dotnet restore eGestion360-Web.sln
dotnet build eGestion360Web.csproj --configuration Debug --no-restore
dotnet build eGestion360Web.csproj --configuration Release --no-restore
dotnet test eGestion360Web.Tests/eGestion360Web.Tests.csproj --configuration Debug --no-restore
```

## Pruebas contra SQL Server (servidor local)

Lo que SQLite no puede probar (Row-Level Security, claves foráneas compuestas reales, planes de ejecución) se prueba en
`SqlServer/` contra el **SQL Server de esta máquina en `localhost,1433`** (hoy SQL Server 2025 Developer), con
autenticación de Windows y sin claves. Cada corrida crea una base propia con nombre único (`egestion_prueba_…`) con nivel
de compatibilidad 160 (el de eBD_SPD en Somee, SQL Server 2022), la llena con datos inventados y la borra al terminar.
**Nunca se conectan a eBD_SPD.**

- Se marcan con `[FactSqlServer]` y el rasgo `Categoria=SqlServer`.
- Orden de búsqueda del servidor: la variable de entorno `EGESTION_PRUEBAS_SQLSERVER` (cadena de conexión sin base, para
  otro servidor; nunca apuntarla a uno con datos reales); si no existe, `localhost,1433`; si tampoco responde, LocalDB si
  está instalado (es lo que trae el runner de GitHub Actions). Si no hay ninguno, las pruebas aparecen como **omitidas**
  con el motivo, no como fallidas.
- Para ensayar scripts de `2 - Script SQL/` contra una copia real de producción (con datos personales, solo en esta PC y
  fuera del repositorio) se restauran bases `egestion_…` en ese mismo servidor; se borran al terminar y la copia se
  elimina al cerrar F1. Producción es SQL Server 2022: las bases de ensayo se dejan en compatibilidad 160.
- La base de las pruebas con la política encendida (`SqlServer/Rls/EntornoRlsReal`) aplica los scripts 036 y 037 y las
  sentencias con las que cada script posterior agrega sus tablas a `seg.pol_tenant`, tomadas de su texto: un script nuevo
  entra solo. Las pruebas sobre SQLite no ven la política; lo que escriba o lea datos de tenant desde una pantalla sin
  tenant (sin sesión o del operador) necesita una prueba aquí.

```bash
dotnet test eGestion360Web.Tests/eGestion360Web.Tests.csproj --filter "Categoria=SqlServer"
```

| Carpeta | Qué prueban |
|---|---|
| `SqlServer/Tenancy/TenantsSqlServerTests` | Paso F1.1: el modelo de EF y el script `025_tenants.sql` crean la misma tabla `saas.tenants` (columnas, índices, CHECK, clave foránea y el valor por defecto del uid); el script deja los tenants de D18 con ids en el orden de las empresas; EF le da un uid a un tenant nuevo sin pedírselo; y el resolutor devuelve nulo, sin fallar, con una empresa creada antes de F1.1 (`id_tenant` nulo). |
| `SqlServer/Rls/RlsPocTests` | Prueba de concepto de RLS (paso F0.5, ADR-001 y ADR-015) sobre un esquema de laboratorio (`poc_*`): sin contexto no se ve nada, la base entrega solo el tenant aunque EF no filtre, rechaza escribir en otro tenant, la clave foránea compuesta, el contexto de solo lectura, el pool de conexiones, el job que recorre tenants, la tabla mixta, el ámbito de plataforma, que el usuario de la aplicación no puede apagar la política y que la consulta del tenant busca por el índice |

## Qué cubren

| Carpeta | Qué prueban |
|---|---|
| `Services/Personas/NombresPersonaTests`, `DocumentosIdentidadTests`, `ContactoPersonaTests` | Reglas puras (sin base de datos): nombres, DNI y otros documentos, teléfonos y correos |
| `Services/Personas/PersonaValidacionServiceTests` | `IPersonaValidacionService` contra los catálogos: documento, código de empleado, cargo, edad, licencia, contacto, fechas laborales, tarifa y moneda |
| `Services/Personas/PersonaServiceTests` | `IPersonaService`: alta con verificación entre empresas (D8) y detección de parecidas, edición protegida por empresa, y fusión de fichas |
| `Services/Personas/VinculoServiceTests` | `IVinculoService`: alta de un cliente natural que reutiliza a la persona (de la empresa o de otra con verificación), reactivación, baja, consulta de vínculos, razón social al día, privacidad entre empresas y su bitácora e historial; también el cliente que luego es empleado, y que dar de baja a quien solo es cliente apaga a la persona |
| `Services/Personas/UsuarioPersonaServiceTests` | `IUsuarioPersonaService` (script 021): crear y vincular la persona de un usuario, vínculo de tipo «usuario» con su empresa o la de la plataforma, persona con dos usuarios, quitar y reabrir, verificación D8, parecidas, separación entre empresas, bitácora solo del campo `PersonaId` (nunca la contraseña) e historial; nadie quita la persona de su propio usuario |
| `Services/Auditoria/AuditoriaCambiosInterceptorTests` | La bitácora por campo: altas, modificaciones, bajas, enmascarado del documento y atomicidad |
| `Arquitectura/ArnesAislamientoTests` | Arnés de aislamiento (paso F0.6): compara el modelo de EF con `Arquitectura/ClasificacionDeTablas` (las 60 tablas de eBD_SPD y las 6 contables del modelo, cada una con su regla: tenant, mixta, infraestructura, global, plataforma o legado). Falla si aparece una tabla sin clasificar, si una tabla de tenant nueva nace sin `id_tenant` o si la lista de pendientes de `id_tenant` no se mantiene al día; esa lista quedó vacía en F1.2 y ya no puede volver a crecer. `Informe_de_aislamiento` deja el estado en la salida de la prueba |
| `Services/Tenancy/TenantMiddlewareTests`, `ResolvedorDeTenantTests` | Paso F1.1: el middleware fija el tenant de la empresa de la sesión (nunca el de la URL ni el de un encabezado), abre el ámbito de log con tenant, empresa, usuario y correlación (con `Infra/RegistroEnMemoria`), devuelve el id de correlación en la respuesta y tolera peticiones sin sesión o sin empresa; el resolutor lee `empresas.id_tenant`, recuerda el resultado y no guarda los nulos. |
| `Services/Tenancy/TenantEntidadTests` | La entidad `Tenant` (script 025): CHECK de tipo y estado, código y uid únicos, un solo tenant interno, clave foránea de las empresas y borrado protegido. |
| `Paginas/EmpresasTenantTests` | Paso F1.1: crear una empresa exige un tenant válido y no cancelado (también frente a un id manipulado), editar nunca cambia el tenant, y las pantallas lo muestran. |
| `Services/Tenancy/TenantAlGuardarInterceptorTests` | Paso F1.2: el interceptor asigna el `id_tenant` al insertar (de la empresa, del padre, de los hijos, de la persona de la bitácora o de la petición), respeta el que ya viene puesto, falla sin tenant en lugar de guardar la fila sin dueño, no deja cambiar el tenant de una fila guardada (ni borrarlo con una entidad de formulario), deja global la fila mixta sin empresa y rechaza referencias a otro tenant. Todos los contextos de `BaseDeDatosDePrueba` lo llevan, como la aplicación; `DatosBase.EmpresaA2` es una segunda empresa del mismo tenant que la A, para compartir personas |
| `SqlServer/Tenancy/TenantAlGuardarSqlServerTests` | Paso F1.2 contra SQL Server (LocalDB): el interceptor del tenant junto con el de auditoría, con transacciones y claves generadas por la base; el resolvedor, con su propia conexión, no se bloquea contra la transacción del guardado |
| `Arquitectura/ScriptsIdTenantTests` | Paso F1.2: los scripts 026 a 030 agregan `id_tenant` exactamente a las tablas de tenant de la base que clasifica el arnés, cada ROLLBACK cubre las mismas tablas que su cambio, son ASCII y el 027 solo desactiva el disparador de la bitácora dentro de su transacción. El comportamiento de los scripts se ensaya sobre una restauración de la copia real |
| `Arquitectura/FiltroDeTenantTests` | Paso F1.3a: todas las entidades de tenant llevan el filtro global `tenant` y ninguna otra; con dos tenants, una fila de cada entidad: cada contexto ve solo lo suyo, una petición sin tenant no ve nada de tenant, la plataforma lo ve todo y las tablas mixtas dejan ver la fila global. `BaseDeDatosDePrueba.CrearComo(idTenant, plataforma)` arma un contexto CON filtro; los demás no lo llevan |
| `Arquitectura/FiltroDeBorradoTests` | Paso F1.3c: el filtro global `borrado` esta en las 13 entidades con `Eliminado` que nadie referencia y en ninguna de las 19 que otras referencian (listas fijas); una hoja con el filtro nunca es referenciada; con una fila viva, una borrada y una de otro tenant por hoja, una consulta normal devuelve solo la viva, ignorar solo `borrado` devuelve la borrada sin salirse del tenant e ignorar los dos devuelve tambien el otro tenant. `Infra/FilasDePrueba` arma y lee filas minimas de cualquier entidad (lo comparte con `FiltroDeTenantTests`) |
| `Services/Tenancy/AmbitoDePlataformaTests` | Paso F1.3a: la lista de rutas de plataforma es la revisada (sin sesión y del administrador general), el filtro la aplica solo a la sesión que corresponde, `TenantContext.Fijar`/`FijarPlataforma` para procesos de fondo, y el código de la aplicación no usa `IgnoreQueryFilters` ni arma su propio `DbContext` |
| `SqlServer/Tenancy/OutboxTenantSqlServerTests` | Paso F1.3a contra SQL Server: el despachador del outbox lee la cola en plataforma y cada manejador corre con el tenant de la empresa de su evento, viendo solo lo de ese tenant |
| `Arquitectura/ScriptsContraerTests` | Paso F1.3b: toda relacion de EF entre tablas de tenant de la base es una clave foranea COMPUESTA `(id_tenant, ...)` en algun script 031 a 035 (sin repetirse; 78 en total) y cada ROLLBACK devuelve las claves simples; los scripts son ASCII. El comportamiento de los scripts se ensaya sobre una restauracion de la copia real |
| `Arquitectura/ScriptsRlsTests` | Paso F1.4a: la política del script 036 cubre exactamente las tablas de tenant e infraestructura de la base que clasifica el arnés (menos `domain_events`) y las 2 mixtas; cada tabla lleva 1 FILTER (salvo `empresas`) y 4 BLOCK con la función que le toca; 199 predicados en total; el 036 la crea apagada, el 037 la enciende y el de emergencia la apaga; los scripts son ASCII |
| `SqlServer/Rls/RlsRealSqlServerTests` | Paso F1.4a contra SQL Server (LocalDB): sobre el esquema que crea EF y tablas mínimas para las que EF no mapea, se aplican 036 y 037 y, tabla por tabla y por SQL directo, cada tenant ve solo lo suyo, sin contexto no se ve nada de tenant, las mixtas dejan ver las globales, `empresas` se lee abierta, `domain_events` no tiene política, no se escribe en otro tenant, no se cambia el tenant de una fila ni el contexto de la sesión. La comprobación tabla por tabla incluye las tablas de los scripts posteriores (038 en adelante: accesos, permisos de rol, Psicología, auditoría y reportes), cada una con sus 5 predicados |
| `Arquitectura/RlsDeTablasPosterioresTests` | Toda tabla de tenant o mixta que crea un script posterior a F1 entra a `seg.pol_tenant` en su script con un filtro y cuatro bloqueos y las funciones de su categoría, y la política no recibe tablas sin clasificar (no necesita SQL Server). Desde F1.10c: las cuatro tablas del plano de control llevan los 4 bloqueos y ningún filtro, y una tabla de `saas` con `id_tenant` obligatorio que no los lleve hace fallar la prueba |
| `Arquitectura/ScriptsPlanoDeControlTests` | Paso F1.10c (D90 y D91): el 052 pone los 16 bloqueos con su función y solo agrega; el 053 exige el 052, cuenta lo que retira y declara que no tiene reversa; los dos son ASCII; el script de emergencia fija el suscriptor antes de escribir; y el modelo de EF ya no conoce `empresa_rol_permisos` ni `es_admin` |
| `SqlServer/Rls/AltaDeSuscriptorConRlsSqlServerTests` | El alta de un suscriptor con la política encendida: todo queda en el tenant nuevo en una sola transacción, otro tenant y la plataforma no lo ven, un fallo en el último paso no deja filas, y una conexión abierta para un alta no ve ni escribe nada hasta recibir su tenant, una sola vez. |
| `SqlServer/Rls/ClavesConRlsSqlServerTests` | Cambiar la clave de un usuario de empresa con la política encendida: con el código sin sesión, por el operador desde sus dos pantallas (en la plataforma y dentro de otro tenant) y la propia persona; cada cambio deja su auditoría en el tenant del usuario |
| `Arquitectura/ClavesYTenantTests` | Toda pantalla que cambie la clave de un usuario llama antes a `FijarTenantDelUsuarioAsync` |
| `Services/Identidad/RestablecerClaveTests` | El código para restablecer la clave: al quinto intento fallido se anula (también tras reiniciar) y el usuario queda 15 minutos sin códigos; tres códigos por ventana; el contador es del usuario y aguanta muchas peticiones a la vez; el código siempre tiene 6 dígitos |
| `Paginas/AltaPublicaYOlvidoDeClaveTests` | `/Register` no recibe datos ni tiene formulario; `/ForgotPassword` responde igual exista o no el correo y salga o no el envío, y limpia los códigos vencidos |
| `Services/CorreoDeClaveTests` | El nombre de usuario llega como texto, no como etiquetas, a los correos de clave (corre sola porque lee la consola) |
| `Arquitectura/SecretosEnArchivosTests` | Ningún archivo del repositorio lleva un secreto escrito: cadena de conexión con clave, variables de consola, `sqlcmd -P`, `appsettings*.json` y `web.config`, valores por omisión en el código, claves de cifrado, pares «usuario / contraseña», `INSERT` y tablas de documentos con contraseñas, y hashes en scripts. El aviso dice archivo, línea y regla, nunca el valor; los ejemplos inventados comprueban que cada regla detecta y que no confunde los marcadores |
| `SqlServer/Rls/ContextoDeSesionSqlServerTests` | Paso F1.4b contra SQL Server (LocalDB) con la política RLS encendida: el interceptor de conexión fija el tenant, y cada contexto de EF ve solo su tenant en todas las tablas aunque el filtro de EF esté apagado; sin tenant o en plataforma no se ve ninguna fila de tenant; cambiar el tenant con la conexión abierta, o abrirla sin pasar por EF, hace fallar el comando; el pool no arrastra el tenant anterior |
| `SqlServer/Rls/AplicacionConRlsSqlServerTests` | Paso F1.4b: la aplicación armada como en `Program.cs` sobre la base con la política encendida: guardar asigna el tenant y la base lo acepta, sin el interceptor la base rechaza una fila de otro tenant, la tasa oficial global solo se escribe en plataforma, la plataforma no ve datos de tenant pero sí el directorio de empresas, el resolvedor (empresas sin contexto, personas solo desde su tenant, tenant interno) y el despachador del outbox |
| `Arquitectura/ConexionesDirectasTests` | Paso F1.4b: ningún código abre conexiones a mano (`new SqlConnection` solo en `BloqueoJob`; `GetDbConnection()` solo abriendo por EF), cada `CreateScope` declara `Fijar` o `FijarPlataforma` (tres excepciones documentadas) y `Program.cs` registra el interceptor de contexto de sesión |
| `Services/TasasCambio/TasasCambioEnPlataformaTests` | Paso F1.4b: una ejecución del job de la tasa oficial corre en ámbito de plataforma y sin tenant |
| `Services/Tenancy/TenantDeSoporteTests` | Paso F1.4c: el tenant de soporte es solo del administrador general sin empresa (nunca desde la petición), el middleware lo fija como tenant de la petición y lo anota en el log (`Soporte:True`), y `TenantDeSoporteRequeridoPageFilter` lleva a elegirlo, devuelve a la pantalla pedida y no interviene en las demás ni con otras sesiones |
| `Paginas/SoporteTests` | Paso F1.4c: `/Admin/Soporte` solo para el administrador general sin empresa, lista los tenants (sin los cancelados) con sus empresas, elegir guarda el tenant en la sesión y solo redirige a rutas locales, un tenant inexistente o cancelado no se elige, entrar desde la lista de empresas y salir. F1.9c: sin motivo o con una duración que no se ofrece no se entra, la entrada guarda motivo (correos ocultos), duración y vencimiento, avisa solo a los suscriptores cliente y dice cuántos correos salieron, y cambiar de suscriptor deja la salida |
| `Services/Tenancy/SoporteVencidoTests` | Paso F1.9c: el soporte vale hasta su hora y ni un momento más, la petición que empezó a tiempo no lo pierde a mitad, sin hora de vencimiento no vale, y al vencer se retira, deja una sola salida «vencido» y se avisa en pantalla una vez |
| `Services/Plataforma/AvisoDeSoporteTests` | Paso F1.9c: el aviso escribe solo a los administradores activos de ese suscriptor (no a quien entra), lleva fecha, duración y motivo con el texto escapado, deja la petición en su ámbito y nunca falla |
| `SqlServer/Rls/SoporteConRlsSqlServerTests` | Paso F1.4c con la política RLS encendida (LocalDB): el administrador general crea, edita y elimina una empresa de un tenant con una sesión sin tenant (sin fijarlo, la base lo rechaza) y, con el middleware real, con tenant de soporte ve solo los datos de ese tenant, sin él ninguno, y cambiarlo cambia lo que entrega la base. F1.9c: vencido ya no entrega datos, y el aviso encuentra a quien administra el suscriptor desde una petición de plataforma |
| `Services/Plataforma/ServicioDeAccesosTests` | Paso F1.9d (ADR-032): la lista dice quién entra y por qué no; suspender deja la marca, la auditoría en las dos tablas y saca a la persona; guardar su usuario no la reactiva; no se suspende a la única administración; quitar la suspensión; dar acceso con persona registrada o escrita; los rechazos no dejan nada guardado; y el tope de usuarios cuenta esos accesos, no los del operador |
| `SqlServer/Rls/AccesosConRlsSqlServerTests` | Paso F1.9d con la política RLS encendida: desde la plataforma la consola da, lista, suspende y recupera un acceso dentro del suscriptor y vuelve a su ámbito; las filas no se ven desde otro suscriptor ni desde la plataforma |
| `SqlServer/Rls/PlanoDeControlConRlsSqlServerTests` | Paso F1.10c con la política encendida: la base rechaza crear, cambiar o borrar filas de otro suscriptor en las cuatro tablas del plano de control y las deja leer; un suscriptor nuevo solo nace de una conexión sin suscriptor; y funcionan el cambio de estado y de plan, invitar, reenviar y anular, y guardar a un usuario que entra a dos suscriptores. En el mismo archivo, `ScriptsDeF110SqlServerTests` corre el 052 real dos veces, su reversa y las negativas del 053 |
| `Paginas/CuentaCompartidaTests` | Paso F1.10a (ADR-027): en una cuenta que entra a más de un sitio, quien administra una empresa no cambia usuario, correo ni cambio de contraseña; apagar o quitar la persona solo afecta a la suya; el operador, la propia persona y las cuentas de un solo suscriptor siguen igual |
| `Paginas/SoloCamposDelRegistroTests` | Paso F1.10a: un formulario llena solo los campos del registro que edita; las relaciones y el suscriptor no se toman de la petición (se comprueba sobre todo el modelo de EF y con el enlazador real de MVC) |
| `Paginas/ReferenciasDeEmpresaTests` | Paso F1.10a: vehículo, tipo, ruta, taller, categoría, empleado, condición de pago y producto tienen que ser de la empresa en sesión; lo propio se acepta, también un registro ya desactivado al corregir historial |
| `Paginas/QuienDaAdministracionTests` | Paso F1.10a: crear, invitar o cambiar cuentas de administrador es de quien ya administra la empresa o de la plataforma; «Superadmin del sistema» solo lo asigna la plataforma; el rol de un usuario nuevo es de su empresa |
| `Arquitectura/VerificacionesDeSalidaF1Tests` | Salida de F1 a producción: las comprobaciones de solo lectura de `1 - Documetacion/Operacion/F1` llevan la misma lista de 41 tablas con `id_tenant` que clasifica el arnés, sus 18 claves únicas existen en los scripts 031 a 035, los cuatro `.sql` son ASCII y no tienen ninguna sentencia de escritura, y todos devuelven el resumen. Las comprobaciones en sí se ejecutan con `ejecutar_verificacion.ps1` contra LocalDB o producción, no en la suite |
| `Paginas/EntradasSinSitioTests` | ADR-030: la clave correcta sin ningún sitio donde trabajar deja `sesion.entrada` fallido (`sin_acceso`, `sin_persona` o `cuenta_<estado>`) en `/Login` y en `/SeleccionarContexto`, una fila por cuenta, dirección y hora, con el mismo mensaje aunque la auditoría falle; con la sesión ya iniciada no se registra |
| `SqlServer/Identidad/IntentosSimultaneosSqlServerTests` | ADR-027, D46: con 40 intentos a la vez sobre una cuenta, cada uno con su propia conexión, solo se toman cinco y solo se comprueban cinco claves o cinco códigos, y el bloqueo se registra una vez |
| `Paginas/LoginTests` | Inicio de sesión (paso F0.7): entra con una clave guardada con BCrypt; una guardada en texto plano se rechaza aunque coincida y no se convierte, con el mismo mensaje que una clave equivocada (prueba el `LoginModel` con `Infra/SesionFalsa`); y, desde el script 021, que sin persona vinculada (o con la persona eliminada o fusionada) no se entra, que el mensaje de la clave equivocada no lo delata y que la sesión guarda el nombre corto de la persona; y, desde F1.4b, que al entrar queda fijado el tenant del usuario (el de su empresa, o el interno si no tiene empresa) y que una clave equivocada no fija ninguno |
| `Services/EmpresaRequeridaTests` | `AuthHelper.GetEmpresaIdRequerida` y `EmpresaRequeridaPageFilter` (con una sesión en memoria, `Infra/SesionFalsa`): qué rutas de Flota exige empresa, adónde se desvía cada sesión y que ninguna página vuelva a caer en la empresa 1 (la prueba lee los `.cs` de `Pages/`) |

## La base de prueba

`Infra/BaseDeDatosDePrueba` crea una base SQLite con **el mismo modelo de EF** que usa la aplicación y los catálogos
de `Infra/DatosBase` (tipos de documento con sus patrones, las 9 categorías de licencia, 5 cargos base y dos
empresas). Cada `Crear()` devuelve un contexto nuevo sobre la misma base, como si fuera otra petición.
`Infra/RelojFijo` fija el día para que las pruebas con fechas no dependan de cuándo se corren.

Diferencias con SQL Server que el proyecto compensa:

- SQLite no genera `rowversion`: se desactiva `token_concurrencia`.
- `persona_documentos.numero_normalizado` es una columna calculada y persistida en SQL Server; en SQLite se
  emula con una columna generada y la misma regla.

## Lo que estas pruebas NO cubren

- Índices únicos filtrados (por ejemplo, un solo cliente por vínculo), claves foráneas compuestas, el disparador de
  inmutabilidad de la bitácora y las restricciones `CHECK`: viven en la base y los cubren los scripts SQL con su
  `PRECHECK` y `POSTCHECK`.
- La concurrencia optimista (`token_concurrencia`).
- Las pantallas Razor.

## Convenciones

- Nombres de prueba en español, con la regla que se comprueba (`Crear_exige_el_rol_de_empleado`).
- Una prueba que necesita datos los crea ella misma con códigos y documentos propios.
- Las pruebas de seguridad entre empresas (que una empresa no vea ni modifique lo de otra) son obligatorias para
  cada servicio nuevo que lea o escriba datos compartidos.
