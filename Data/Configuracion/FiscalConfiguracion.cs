using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using eGestion360Web.Models;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Data.Configuracion
{
    // Configuración fiscal (script 054). Las claves foráneas compuestas (id_tenant, ...) y las restricciones CHECK las pone el
    // script; aquí van las relaciones y los índices únicos que la aplicación da por hechos.

    public sealed class FiscalDatosEmisorConfiguracion : IEntityTypeConfiguration<FiscalDatosEmisor>
    {
        public void Configure(EntityTypeBuilder<FiscalDatosEmisor> entity)
        {
            entity.HasKey(e => e.IdDatosEmisor);
            entity.HasIndex(e => e.IdEmpresa).IsUnique().HasDatabaseName("UX_fiscal_datos_emisor_empresa");
            entity.HasOne<Empresa>().WithMany().HasForeignKey(e => e.IdEmpresa).OnDelete(DeleteBehavior.Restrict);
        }
    }

    public sealed class FiscalEstablecimientoConfiguracion : IEntityTypeConfiguration<FiscalEstablecimiento>
    {
        public void Configure(EntityTypeBuilder<FiscalEstablecimiento> entity)
        {
            entity.HasKey(e => e.IdEstablecimiento);
            entity.HasIndex(e => new { e.IdEmpresa, e.Codigo }).IsUnique().HasDatabaseName("UX_fiscal_establecimientos_empresa_codigo");
            entity.HasOne<Empresa>().WithMany().HasForeignKey(e => e.IdEmpresa).OnDelete(DeleteBehavior.Restrict);
        }
    }

    public sealed class FiscalPuntoEmisionConfiguracion : IEntityTypeConfiguration<FiscalPuntoEmision>
    {
        public void Configure(EntityTypeBuilder<FiscalPuntoEmision> entity)
        {
            entity.HasKey(e => e.IdPuntoEmision);
            entity.HasIndex(e => new { e.IdEstablecimiento, e.Codigo })
                  .IsUnique()
                  .HasDatabaseName("UX_fiscal_puntos_emision_establecimiento_codigo");
            entity.HasOne(e => e.Establecimiento).WithMany(s => s.Puntos).HasForeignKey(e => e.IdEstablecimiento)
                  .OnDelete(DeleteBehavior.Restrict);
        }
    }

    public sealed class FiscalAutorizacionConfiguracion : IEntityTypeConfiguration<FiscalAutorizacion>
    {
        public void Configure(EntityTypeBuilder<FiscalAutorizacion> entity)
        {
            entity.HasKey(e => e.IdAutorizacion);
            entity.HasIndex(e => new { e.IdPuntoEmision, e.TipoDocumento, e.RangoInicial })
                  .HasDatabaseName("IX_fiscal_autorizaciones_punto");
            entity.HasOne(e => e.PuntoEmision).WithMany(p => p.Autorizaciones).HasForeignKey(e => e.IdPuntoEmision)
                  .OnDelete(DeleteBehavior.Restrict);
        }
    }

    public sealed class FiscalNumeroAnuladoConfiguracion : IEntityTypeConfiguration<FiscalNumeroAnulado>
    {
        public void Configure(EntityTypeBuilder<FiscalNumeroAnulado> entity)
        {
            entity.HasKey(e => e.IdAnulado);
            entity.HasIndex(e => new { e.IdEmpresa, e.NumeroFiscal }).IsUnique().HasDatabaseName("UX_fiscal_numeros_anulados_empresa_numero");
            entity.HasIndex(e => new { e.IdAutorizacion, e.Numero }).HasDatabaseName("IX_fiscal_numeros_anulados_autorizacion");
            entity.HasOne(e => e.Autorizacion).WithMany().HasForeignKey(e => e.IdAutorizacion).OnDelete(DeleteBehavior.Restrict);
        }
    }
}
