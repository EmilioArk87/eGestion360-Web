using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Eventos;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.TasasCambio;
using eGestion360Web.Services.Tenancy;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// El acceso anónimo a las páginas de mantenimiento (/ValidarEmails, config SMTP…) lo cierra PermisosPageFilter:
// una pantalla que exige permiso exige sesión (F1.6e-3; antes lo hacía AdminOnlyPageFilter, ya retirado).
// EmpresaRequeridaPageFilter desvía a quien no trae empresa en la sesión (el administrador general) de las pantallas
// de Flota, que operan sobre una sola empresa y ya no caen en la empresa 1 por defecto. Ver el filtro.
builder.Services.AddRazorPages()
    .AddMvcOptions(options =>
    {
        options.Filters.Add<EmpresaRequeridaPageFilter>();
        options.Filters.Add<AmbitoDePlataformaPageFilter>();   // F1.3: pantallas que ven todos los tenants (lista revisada)
        options.Filters.Add<TenantDeSoporteRequeridoPageFilter>();   // F1.4c: pantallas de datos de un tenant: el administrador general elige antes cuál
        options.Filters.Add<DerechoDeModuloPageFilter>();   // F1.7: cada carpeta de módulo exige el derecho de uso del módulo (403 si no)
        options.Filters.Add<eGestion360Web.Services.Permisos.PermisosPageFilter>();   // F1.6b: permiso de cada pantalla; por omisión solo anota lo que negaría (Permisos:Modo)
        options.ModelMetadataDetailsProviders.Add(new eGestion360Web.Services.Formularios.SoloCamposDelRegistro());   // F1.10a: un formulario no llena relaciones ni el suscriptor
    });
builder.Services.Configure<eGestion360Web.Services.Permisos.OpcionesDePermisos>(builder.Configuration.GetSection(eGestion360Web.Services.Permisos.OpcionesDePermisos.Seccion));

// Add Entity Framework with SQL Server.
// La cadena ya no vive en appsettings.json: viene de la variable de entorno
// ConnectionStrings__DefaultConnection (ver 1 - Documetacion/CONFIGURACION_SECRETOS.md).
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Falta la variable de entorno ConnectionStrings__DefaultConnection. " +
        "Ver 1 - Documetacion/CONFIGURACION_SECRETOS.md.");
}

// Bitácora de cambios de la persona maestra: el interceptor escribe en bitacora_cambios, dentro del mismo
// guardado, el historial por campo de Persona, PersonaDocumento, PersonaEmpresa y Empleado (decisión D9).
// El usuario y la empresa salen de la sesión.
builder.Services.AddScoped<IContextoAuditoria, ContextoAuditoriaHttp>();
// F1.8 (ADR-030): auditoría de seguridad y de plataforma. Es un singleton que escribe cada evento con su propio ámbito de servicios.
builder.Services.AddSingleton<IAuditoriaDeSeguridad, AuditoriaDeSeguridad>();
builder.Services.AddScoped<ConstructorDeEventosDeAdministracion>();
builder.Services.AddScoped<AuditoriaCambiosInterceptor>();
// El interceptor del tenant va DESPUES del de auditoria: este agrega las filas de la bitacora antes de guardar (F1.2).
builder.Services.AddScoped<TenantAlGuardarInterceptor>();
// F1.4b: cada conexión que abre EF lleva en SESSION_CONTEXT el tenant y el ámbito de ITenantContext (de solo lectura): es lo
// que lee la política RLS de los scripts 036 y 037. Con la política apagada no cambia ningún resultado.
builder.Services.AddScoped<ContextoDeSesionInterceptor>();
builder.Services.AddDbContext<ApplicationDbContext>((sp, options) =>
{
    options.UseSqlServer(connectionString);
    options.AddInterceptors(sp.GetRequiredService<AuditoriaCambiosInterceptor>(),
        sp.GetRequiredService<TenantAlGuardarInterceptor>(),
        sp.GetRequiredService<ContextoDeSesionInterceptor>());
});

// Add Password Service
builder.Services.AddScoped<IPasswordService, PasswordService>();

// Add Encryption Service (for email passwords)
builder.Services.AddScoped<IEncryptionService, EncryptionService>();

// Add Email Configuration Service
builder.Services.AddScoped<IEmailConfigurationService, EmailConfigurationService>();

// Add Email Service
builder.Services.AddScoped<IEmailService, EmailService>();

// Add Email Manager Service
builder.Services.AddScoped<EmailManagerService>();

// Add Password Reset Service
builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();

// Add KPI Service
builder.Services.AddScoped<KpiService>();

// ── Bus de eventos / Outbox (Fase 0 Sprint 2) ──────────────────────────────
// HttpContextAccessor: el publisher necesita el username de sesión para auditoría.
builder.Services.AddHttpContextAccessor();

// ── Tenant de la petición (Fase 1, paso F1.1) ──────────────────────────────
// El middleware fija el tenant (por ahora, el de la empresa de la sesión) y abre el ámbito de log con
// tenant, empresa, usuario e id de correlación. ITenantContext lo leen EF, RLS y los servicios.
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IResolvedorDeTenant, ResolvedorDeTenantEf>();
builder.Services.AddScoped<IDerechosDeUso, DerechosDeUso>();   // F1.7: derechos de uso y estado del tenant (caché de 30 s)
builder.Services.AddScoped<eGestion360Web.Services.Plataforma.IServicioDeSuscriptores, eGestion360Web.Services.Plataforma.ServicioDeSuscriptores>();   // F1.9a: consola del operador (estado y plan de cada suscriptor)
builder.Services.AddScoped<eGestion360Web.Services.Plataforma.IServicioDeAltaDeSuscriptores, eGestion360Web.Services.Plataforma.ServicioDeAltaDeSuscriptores>();   // F1.9b: alta de un suscriptor
builder.Services.AddScoped<eGestion360Web.Services.Plataforma.IAvisoDeSoporte, eGestion360Web.Services.Plataforma.AvisoDeSoporte>();   // F1.9c: correo a quien administra el suscriptor
builder.Services.AddScoped<eGestion360Web.Services.Plataforma.IServicioDeAccesos, eGestion360Web.Services.Plataforma.ServicioDeAccesos>();   // F1.9d: accesos de las personas desde la consola
builder.Services.AddScoped<eGestion360Web.Services.Permisos.IEvaluadorDePermisos, eGestion360Web.Services.Permisos.EvaluadorDePermisos>();   // F1.6a: permisos efectivos (caché de 30 s); nada lo llama hasta F1.6b
builder.Services.AddSingleton<eGestion360Web.Services.Permisos.IRequisitosDePaginas, eGestion360Web.Services.Permisos.RequisitosDePaginas>();   // F1.6e-2: qué exige cada pantalla, para ocultar lo que no se puede abrir
builder.Services.AddScoped<eGestion360Web.Services.Permisos.IPermisosDeLaPeticion, eGestion360Web.Services.Permisos.PermisosDeLaPeticion>();
builder.Services.AddScoped<eGestion360Web.Services.Permisos.DecisorDeVisibilidad>();
builder.Services.AddScoped<eGestion360Web.Services.Navegacion.INavegacionService, eGestion360Web.Services.Navegacion.CatalogoDeNavegacion>();   // Menú configurable: catálogo único de navegación recortado por módulos y permisos
builder.Services.AddScoped<eGestion360Web.Services.Permisos.IPermisosDeRol, eGestion360Web.Services.Permisos.PermisosDeRol>();   // F1.6e: la pantalla de roles guarda en rol_permisos y avisa al evaluador
builder.Services.AddScoped<LectorDeAuditoria>();   // F1.8c: las pantallas de auditoría (solo leen)
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());   // los procesos de fondo fijan su tenant en TenantContext

// Publisher: scoped (comparte DbContext con el caller para commit atómico).
builder.Services.AddScoped<IDomainEventPublisher, DomainEventPublisher>();

// Registro de handlers. Cada módulo agregará sus propios handlers acá.
// LoggingDomainEventHandler es el smoke-test: acepta TODOS los eventos y los loguea.
builder.Services.AddScoped<IDomainEventHandler, LoggingDomainEventHandler>();

// Handler contable (Fase 2). DESHABILITADO por ahora: su mapeo evento→cuentas todavía
// no está implementado (ver ConstruirAsientoAsync). Habilitarlo cuando existan el plan de
// cuentas por empresa y las reglas de mapeo validadas contra fuente oficial. Requiere haber
// ejecutado 2 - Script SQL/010_ct_nucleo_contable.sql.
// builder.Services.AddScoped<IDomainEventHandler, eGestion360Web.Services.Contabilidad.ContabilidadEventHandler>();

// Worker que reclama y despacha eventos pendientes del outbox.
builder.Services.AddHostedService<OutboxDispatcherBackgroundService>();

// ── Facturación (Fase 1 Sprint 3 + 4) ──────────────────────────────────────
builder.Services.AddScoped<IFacturacionService, FacturacionService>();
builder.Services.AddScoped<IPagoService, PagoService>();
builder.Services.AddScoped<INotaService, NotaService>();
builder.Services.AddScoped<IConfiguracionFiscalService, ConfiguracionFiscalService>();   // script 054: emisor, establecimientos, puntos de emisión y CAI
builder.Services.AddScoped<eGestion360Web.Services.Catalogos.IServicioDeImpuestos, eGestion360Web.Services.Catalogos.ServicioDeImpuestos>();   // script 059
builder.Services.AddScoped<eGestion360Web.Services.Catalogos.IServicioDeFormasDePago, eGestion360Web.Services.Catalogos.ServicioDeFormasDePago>();
builder.Services.AddScoped<eGestion360Web.Services.Catalogos.IServicioDeCondicionesDePago, eGestion360Web.Services.Catalogos.ServicioDeCondicionesDePago>();
builder.Services.AddScoped<eGestion360Web.Services.Catalogos.IServicioDeProductos, eGestion360Web.Services.Catalogos.ServicioDeProductos>();

// ── Personas (persona maestra: scripts 014 a 018) ──────────────────────────
// Reglas de validación parametrizables en la sección "Personas:Validacion" (si no existe, valen los defaults).
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<PersonaValidacionOptions>(builder.Configuration.GetSection("Personas:Validacion"));
builder.Services.AddScoped<IPersonaValidacionService, PersonaValidacionService>();
builder.Services.AddScoped<IPersonaService, PersonaService>();
builder.Services.AddScoped<IPersonaConsultaService, PersonaConsultaService>();
builder.Services.AddScoped<IPersonaAdminConsultaService, PersonaAdminConsultaService>();
builder.Services.AddScoped<IVinculoService, VinculoService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IPacienteService, eGestion360Web.Services.Psicologia.PacienteService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IEdicionPacienteService, eGestion360Web.Services.Psicologia.EdicionPacienteService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IImportacionPsicologiaService, eGestion360Web.Services.Psicologia.ImportacionPsicologiaService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.ICatalogoPsicologiaService, eGestion360Web.Services.Psicologia.CatalogoPsicologiaService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IAtencionService, eGestion360Web.Services.Psicologia.AtencionService>();
builder.Services.AddScoped<eGestion360Web.Services.Reportes.IMotorReportes, eGestion360Web.Services.Reportes.MotorReportesService>();
// Fuentes de datos de los reportes (ADR-031, RP19 y RP22): cada módulo registra la suya aquí.
builder.Services.AddScoped<eGestion360Web.Services.Reportes.FuenteConstanciaPsicologia>();
builder.Services.AddScoped<eGestion360Web.Services.Reportes.IFuenteDeReporte>(sp => sp.GetRequiredService<eGestion360Web.Services.Reportes.FuenteConstanciaPsicologia>());
builder.Services.AddScoped<eGestion360Web.Services.Reportes.RegistroDeFuentes>();
builder.Services.AddScoped<eGestion360Web.Services.Reportes.IGestionDeReportes, eGestion360Web.Services.Reportes.GestionDeReportes>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IConstanciaService, eGestion360Web.Services.Psicologia.ConstanciaService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IProfesionalService, eGestion360Web.Services.Psicologia.ProfesionalService>();
builder.Services.AddScoped<eGestion360Web.Services.Psicologia.IJornadaService, eGestion360Web.Services.Psicologia.ProfesionalService>();

// Usuarios ↔ personas (script 021): cada usuario del sistema vinculado a la persona que lo usa. La persona de un
// usuario sin empresa (el administrador general) vive en la empresa dueña de la plataforma ("Plataforma:IdEmpresaPropia").
builder.Services.Configure<PlataformaOptions>(builder.Configuration.GetSection("Plataforma"));
builder.Services.AddScoped<IUsuarioPersonaService, UsuarioPersonaService>();

// ── Tasas de cambio (script 020) ───────────────────────────────────────────
// Job que obtiene USD y EUR en lempiras (BCH: API o Excel; euro derivado con el BCE), los valida y los guarda
// versionados en tasas_cambio, con bitácora en tasas_cambio_ejecuciones. Sección "TasasCambio" de appsettings.
// "TasasCambio:Habilitado" es false por omisión: el worker no hace nada y el endpoint responde 404 hasta aplicar el
// script 020 y activarlo. La clave del API del BCH y el token del disparador externo SOLO por variables de entorno
// (TasasCambio__Bch__ApiKey, TasasCambio__Disparador__Token) o user-secrets.
builder.Services.Configure<TasasCambioOptions>(builder.Configuration.GetSection(TasasCambioOptions.Seccion));
builder.Services.AddHttpClient(ClienteHttpTasas.NombreCliente, cliente =>
{
    cliente.Timeout = ClienteHttpTasas.TiempoMaximo;
    cliente.DefaultRequestHeaders.UserAgent.ParseAdd("eGestion360-Web/1.0 (tasas de cambio)");
});
builder.Services.AddSingleton<ClienteHttpTasas>();
builder.Services.AddSingleton<ITasaCambioProveedor, BchApiProveedor>();
builder.Services.AddSingleton<ITasaCambioProveedor, BchExcelProveedor>();
builder.Services.AddSingleton<ITasaCambioProveedor, BceProveedor>();
builder.Services.AddSingleton<TasaCambioValidador>();
// Opciones editables desde la pantalla (script 024): lo guardado en la base rige sobre appsettings, sin reiniciar.
builder.Services.AddSingleton<ITasasCambioConfiguracionService, TasasCambioConfiguracionService>();
builder.Services.AddSingleton<ColaEjecucionTasasCambio>();
builder.Services.AddSingleton<DisparadorExternoTasasCambio>();
builder.Services.AddScoped<IBloqueoJob, BloqueoJobSqlServer>();
builder.Services.AddScoped<ITasasCambioContextos, TasasCambioContextos>();
builder.Services.AddScoped<ITasasCambioNotificador, TasasCambioNotificadorCorreo>();
builder.Services.AddScoped<ITasaCambioSyncService, TasaCambioSyncService>();
builder.Services.AddScoped<ITasaCambioConsultaService, TasaCambioConsultaService>();
builder.Services.AddScoped<TasasCambioPlanificador>();
builder.Services.AddHostedService<TasasCambioBackgroundService>();

// Add session support. Desde F1.5 la sesión ya no dice quién eres (eso lo dice la cookie de autenticación): guarda el estado de
// pantalla, el tenant de soporte del operador y un espejo de la identidad para el código anterior (SesionDesdeIdentidadMiddleware).
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

// ── Identidad global (F1.5, ADR-003): cuentas con membresías, cookie con claims, bloqueo por intentos y MFA ──────────────
builder.Services.Configure<OpcionesDeIdentidad>(builder.Configuration.GetSection(OpcionesDeIdentidad.Seccion));
var opcionesDeIdentidad = builder.Configuration.GetSection(OpcionesDeIdentidad.Seccion).Get<OpcionesDeIdentidad>() ?? new OpcionesDeIdentidad();

// Llaves de Data Protection en saas.llaves_proteccion_datos (D48): la cookie, la sesión y los secretos de MFA sobreviven a un reinicio.
// Requiere el script 038. En Azure las llaves pasan a Key Vault (ADR-016).
builder.Services.AddDataProtection().SetApplicationName("eGestion360");
builder.Services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>>(
    sp => new Microsoft.Extensions.Options.ConfigureOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(
        o => o.XmlRepository = new RepositorioDeLlaves(sp.GetRequiredService<IServiceScopeFactory>())));

builder.Services.AddAuthentication(ReclamosDeIdentidad.Esquema)
    .AddCookie(ReclamosDeIdentidad.Esquema, o =>
    {
        o.Cookie.Name = ".eg360.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.IsEssential = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        // Igual que la petición: el sitio sirve HTTPS en siptecnologia.xyz pero también HTTP en somee.com (sin TLS), donde Secure
        // dejaría la cookie sin enviar.
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(Math.Max(1, opcionesDeIdentidad.MinutosDeInactividad));
        o.SlidingExpiration = true;
        o.LoginPath = "/Login";
        o.AccessDeniedPath = "/SinAcceso";
        o.Events.OnValidatePrincipal = EventosDeCookieDeIdentidad.AlValidarAsync;
    });
builder.Services.AddSingleton<IValidadorDeIdentidad, ValidadorDeIdentidad>();
builder.Services.AddScoped<IBloqueoDeCuentas, BloqueoDeCuentas>();
builder.Services.AddScoped<IServicioMfa, ServicioMfa>();
builder.Services.AddScoped<IDirectorioDeCuentas, DirectorioDeCuentas>();
builder.Services.AddScoped<IAutenticador, Autenticador>();
builder.Services.AddScoped<ISincronizadorDeCuentas, SincronizadorDeCuentas>();
builder.Services.AddScoped<IServicioDeInvitaciones, ServicioDeInvitaciones>();   // F1.5: invitaciones por correo (ADR-028)

var app = builder.Build();

// ── Inicialización de base de datos ────────────────────────────────────────
// OJO: context.Database.Migrate() ejecuta DDL/DML contra la BD real (eBD_SPD).
// Por la "regla de oro" del proyecto, el esquema NO se modifica de forma
// implícita al arrancar. Para aplicar migraciones hay que habilitarlo
// explícitamente con "Database:AutoMigrate": true (previa aprobación /alerta-bd).
// Por defecto solo se reporta si hay migraciones pendientes, sin tocar nada.
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    if (app.Configuration.GetValue("Database:AutoMigrate", false))
    {
        try
        {
            context.Database.Migrate();
            logger.LogInformation("Migraciones EF aplicadas correctamente.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudieron aplicar las migraciones EF.");
        }
    }
    else
    {
        try
        {
            var pendientes = context.Database.GetPendingMigrations().ToList();
            if (pendientes.Count > 0)
            {
                logger.LogWarning(
                    "AutoMigrate deshabilitado. Migraciones EF pendientes ({Cantidad}): {Migraciones}",
                    pendientes.Count, string.Join(", ", pendientes));
            }
            else
            {
                logger.LogInformation("Base de datos al día: no hay migraciones EF pendientes.");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo consultar el estado de las migraciones EF.");
        }
    }
}

// Configure the HTTP request pipeline.
// Forzar HTTPS sólo sirve si el hosting termina TLS. En Somee el puerto 443 acepta la
// conexión pero el handshake falla, así que redirigir deja el portal inaccesible: todo
// HTTP responde 307 hacia una URL que no contesta. El interruptor permite reactivarlo
// apenas haya certificado, sin tocar código ni volver a compilar.
var forzarHttps = app.Configuration.GetValue("Seguridad:ForzarHttps", true);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    if (forzarHttps)
    {
        // HSTS sin TLS operativo dejaría a los navegadores forzando HTTPS por 30 días,
        // bloqueando el acceso incluso después de apagar la redirección.
        app.UseHsts();
    }
}

if (forzarHttps)
{
    app.UseHttpsRedirection();
}
app.UseStaticFiles();

app.UseRouting();
app.UseSession();
app.UseAuthentication();   // F1.5: la identidad sale de la cookie (se valida contra la base cada pocos segundos)
app.UseMiddleware<SoporteVencidoMiddleware>();   // F1.9c: retira el soporte vencido (y deja su salida) antes de fijar el tenant
app.UseMiddleware<TenantMiddleware>();   // después de la autenticación: de la cookie salen la empresa y el tenant
app.UseMiddleware<EstadoDelTenantMiddleware>();   // F1.7: estado del tenant (suspendido/cancelado) y derechos de uso de la petición
app.UseMiddleware<SesionDesdeIdentidadMiddleware>();   // F1.5: espejo de la identidad en la sesión para el código anterior

app.UseAuthorization();

app.MapRazorPages();

// Disparador externo del job de tasas de cambio (POST con X-Job-Token). Minimal API: sin filtros de Razor Pages ni sesión.
app.MapTasasCambioEndpoints();

app.Run();
