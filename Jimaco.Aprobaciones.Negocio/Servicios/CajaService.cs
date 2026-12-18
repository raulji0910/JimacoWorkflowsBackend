using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Utilidades;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jimaco.Aprobaciones.Negocio.Servicios;

/// <summary>
/// Cajas menores de efectivo (2026-11-27, pedido del usuario). Reemplaza los vales de papel: cada
/// peso que entra o sale es un <see cref="MovimientoCaja"/> y el saldo (<see cref="Caja.SaldoActual"/>)
/// está siempre al día. Reglas:
/// <list type="bullet">
/// <item>Dos roles por empresa: administrador (tope, conceptos, recargas, arqueos, anulaciones) y
/// girador (giros, legalizaciones, vueltas). El administrador también puede girar.</item>
/// <item>Nunca se gira ni se reintegra más del efectivo que hay en la caja en ese momento.</item>
/// <item>Toda plata que sale se legaliza: cuánto se utilizó y, en el mismo paso, las vueltas que entrega.
/// Utilizado + vueltas = girado, exacto; lo utilizado nunca pasa de lo girado (2026-12-03, antes quedaba
/// vuelta pendiente o se pagaba reintegro).</item>
/// <item>Un giro puede pagar OC de contado hasta $300.000 (ver <see cref="ReglaGiroCaja"/>: paso del rol que gira la caja):
/// se legaliza solo por la suma de las OC y la diferencia queda como vuelta pendiente (ej. 500.000
/// para OC de 450.000 → 50.000), con aviso al girador y al administrador.</item>
/// <item>Nada se borra: los errores se anulan con motivo. Solo control en el portal, nada en WO.</item>
/// </list>
/// </summary>
public partial class CajaService(
    AppDbContext db,
    TimeProvider reloj,
    INotificacionService notificaciones,
    IAlmacenamientoArchivos almacenamiento,
    ILogger<CajaService>? logger = null) : ICajaService
{
    public const decimal ValorMaximoMovimiento = 100_000_000m;
    public const double HorasEntreRecordatorios = 24;
    private const long TamanoMaximoSoporte = 15_000_000;
    public const int MaximoArchivosPorCarga = 10;

    /// <summary>Fotos, PDF y documentos de Office (2026-12-03: "fotos y/o archivos").</summary>
    private static readonly HashSet<string> TiposArchivoPermitidos = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "application/msword",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.ms-excel",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    };
    private readonly ILogger<CajaService> log = logger ?? NullLogger<CajaService>.Instance;

    // ================= Cajas =================

    public async Task<IReadOnlyList<CajaResumenDto>> ListarAsync(int usuarioId, CancellationToken ct = default)
    {
        var permisos = await PermisosAsync(usuarioId, ct);
        var cajas = await db.Cajas.AsNoTracking().Include(c => c.ActualizadoPorUsuario).OrderBy(c => c.Empresa).ToListAsync(ct);
        var resultado = new List<CajaResumenDto>();
        foreach (var caja in cajas)
        {
            var (admin, girador) = permisos.Para(caja.Empresa);
            if (admin || girador)
                resultado.Add(await ResumenAsync(caja, admin, girador, ct));
        }
        return resultado;
    }

    public async Task<CajaResumenDto> ObtenerAsync(int cajaId, int usuarioId, CancellationToken ct = default)
    {
        var (caja, admin, girador) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        return await ResumenAsync(caja, admin, girador, ct);
    }

    public async Task<CajaResumenDto> ActualizarAsync(int cajaId, ActualizarCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, admin, girador) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        if (dto.Tope <= 0 || dto.Tope > ValorMaximoMovimiento)
            throw new InvalidOperationException("El tope de la caja debe ser mayor que cero.");
        if (dto.SaldoMinimoAlerta < 0 || dto.SaldoMinimoAlerta > dto.Tope)
            throw new InvalidOperationException("El saldo mínimo para avisar debe estar entre 0 y el tope.");

        if (dto.HorasCorreccionGirador is { } horas)
        {
            if (horas < 0 || horas > 720)
                throw new InvalidOperationException("Las horas para corregir giros van de 0 a 720 (30 días).");
            caja.HorasCorreccionGirador = horas;
        }
        caja.Tope = Math.Round(dto.Tope, 0);
        caja.SaldoMinimoAlerta = Math.Round(dto.SaldoMinimoAlerta, 0);
        // Encender guarda la hora: solo las OC que lleguen al paso de entrega desde ahora exigen giro.
        if (dto.ExigirGiro && caja.ExigirGiroDesde is null)
            caja.ExigirGiroDesde = Ahora;
        else if (!dto.ExigirGiro)
            caja.ExigirGiroDesde = null;
        caja.FechaActualizacion = Ahora;
        caja.ActualizadoPorUsuarioId = usuarioId;
        caja.Version = Guid.NewGuid();
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        return await ObtenerAsync(cajaId, usuarioId, ct);
    }

    // ================= Conceptos =================

    public async Task<IReadOnlyList<ConceptoCajaDto>> ListarConceptosAsync(int cajaId, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        return await db.ConceptosCaja.AsNoTracking()
            .Where(c => c.CajaId == cajaId)
            .OrderByDescending(c => c.Activo).ThenBy(c => c.Nombre)
            .Select(c => new ConceptoCajaDto(c.Id, c.Nombre, c.Activo, c.EsPagoOrdenCompra))
            .ToListAsync(ct);
    }

    public const string NombreConceptoPagoOrdenCompra = "PAGO ORDEN DE COMPRA";

    /// <summary>Concepto fijo de pago de OC de la caja; si no existe (caja nueva) lo crea, o marca uno con ese nombre.</summary>
    private async Task<ConceptoCaja> ConceptoPagoOrdenCompraAsync(int cajaId, CancellationToken ct)
    {
        var concepto = await db.ConceptosCaja.FirstOrDefaultAsync(c => c.CajaId == cajaId && c.EsPagoOrdenCompra, ct)
            ?? await db.ConceptosCaja.FirstOrDefaultAsync(c => c.CajaId == cajaId && c.Nombre == NombreConceptoPagoOrdenCompra, ct);
        if (concepto is null)
        {
            concepto = new ConceptoCaja { CajaId = cajaId, Nombre = NombreConceptoPagoOrdenCompra };
            db.ConceptosCaja.Add(concepto);
        }
        concepto.EsPagoOrdenCompra = true;
        concepto.Activo = true;
        return concepto;
    }

    /// <summary>
    /// Crear conceptos lo puede hacer también quien gira (2026-12-02, pedido del usuario: la asistente los
    /// necesita al momento de girar). Renombrar y desactivar sigue siendo solo del administrador.
    /// </summary>
    public async Task<ConceptoCajaDto> CrearConceptoAsync(int cajaId, GuardarConceptoCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var nombre = NormalizarNombre(dto.Nombre, "El nombre del concepto", 100);
        if (await db.ConceptosCaja.AnyAsync(c => c.CajaId == cajaId && c.Nombre == nombre, ct))
            throw new InvalidOperationException($"Ya existe el concepto \"{nombre}\" en esta caja.");
        var concepto = new ConceptoCaja { CajaId = cajaId, Nombre = nombre, Activo = dto.Activo };
        db.ConceptosCaja.Add(concepto);
        await GuardarAsync(ct);
        return new ConceptoCajaDto(concepto.Id, concepto.Nombre, concepto.Activo, concepto.EsPagoOrdenCompra);
    }

    public async Task<ConceptoCajaDto> ActualizarConceptoAsync(int cajaId, int conceptoId, GuardarConceptoCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        var concepto = await db.ConceptosCaja.FirstOrDefaultAsync(c => c.Id == conceptoId && c.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el concepto.");
        var nombre = NormalizarNombre(dto.Nombre, "El nombre del concepto", 100);
        if (await db.ConceptosCaja.AnyAsync(c => c.CajaId == cajaId && c.Id != conceptoId && c.Nombre == nombre, ct))
            throw new InvalidOperationException($"Ya existe el concepto \"{nombre}\" en esta caja.");
        if (concepto.EsPagoOrdenCompra && !dto.Activo)
            throw new InvalidOperationException("Este concepto lo usa el sistema para los giros que pagan OC: no se puede desactivar.");
        concepto.Nombre = nombre;
        concepto.Activo = dto.Activo;
        await GuardarAsync(ct);
        return new ConceptoCajaDto(concepto.Id, concepto.Nombre, concepto.Activo, concepto.EsPagoOrdenCompra);
    }

    // ================= Beneficiarios =================

    public async Task<IReadOnlyList<BeneficiarioCajaDto>> BuscarBeneficiariosAsync(string? texto, int usuarioId, CancellationToken ct = default)
    {
        await ExigirAlgunaCajaAsync(usuarioId, ct);
        var consulta = db.BeneficiariosCaja.AsNoTracking();
        var palabras = (texto ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var palabra in palabras)
            consulta = consulta.Where(b => b.Nombre.Contains(palabra) || b.Cedula.Contains(palabra));
        return await consulta
            .OrderByDescending(b => b.Activo).ThenBy(b => b.Nombre)
            .Take(50)
            .Select(b => new BeneficiarioCajaDto(b.Id, b.Nombre, b.Cedula, b.Telefono, b.Correo, b.EsInterno, b.Activo))
            .ToListAsync(ct);
    }

    public async Task<BeneficiarioCajaDto> CrearBeneficiarioAsync(GuardarBeneficiarioCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        await ExigirAlgunaCajaAsync(usuarioId, ct);
        var beneficiario = new BeneficiarioCaja
        {
            Nombre = "", Cedula = "",
            FechaCreacion = Ahora,
            CreadoPorUsuarioId = usuarioId
        };
        await AplicarBeneficiarioAsync(beneficiario, dto, null, ct);
        db.BeneficiariosCaja.Add(beneficiario);
        await GuardarAsync(ct);
        return MapearBeneficiario(beneficiario);
    }

    public async Task<BeneficiarioCajaDto> ActualizarBeneficiarioAsync(int beneficiarioId, GuardarBeneficiarioCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        await ExigirAlgunaCajaAsync(usuarioId, ct);
        var beneficiario = await db.BeneficiariosCaja.FirstOrDefaultAsync(b => b.Id == beneficiarioId, ct)
            ?? throw new KeyNotFoundException("No se encontró la persona.");
        await AplicarBeneficiarioAsync(beneficiario, dto, beneficiarioId, ct);
        await GuardarAsync(ct);
        return MapearBeneficiario(beneficiario);
    }

    private async Task AplicarBeneficiarioAsync(BeneficiarioCaja b, GuardarBeneficiarioCajaDto dto, int? idActual, CancellationToken ct)
    {
        var nombre = NormalizarNombre(dto.Nombre, "El nombre", 150);
        var cedula = new string((dto.Cedula ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (cedula.Length is < 4 or > 20)
            throw new InvalidOperationException("La cédula es obligatoria (solo números, entre 4 y 20 dígitos).");
        if (await db.BeneficiariosCaja.AnyAsync(x => x.Cedula == cedula && x.Id != (idActual ?? 0), ct))
            throw new InvalidOperationException($"Ya existe una persona con la cédula {cedula}: búscala por su nombre o cédula.");
        var correo = string.IsNullOrWhiteSpace(dto.Correo) ? null : dto.Correo.Trim().ToLowerInvariant();
        if (correo is not null && (correo.Length > 150 || !CorreoValido().IsMatch(correo)))
            throw new InvalidOperationException("El correo no es válido.");
        var telefono = NormalizarTelefono(dto.Telefono);

        b.Nombre = nombre;
        b.Cedula = cedula;
        b.Telefono = telefono;
        b.Correo = correo;
        b.EsInterno = dto.EsInterno;
        b.Activo = dto.Activo;
    }

    // ================= Recargas, arqueos, anulaciones =================

    public async Task<MovimientoCajaDto> RegistrarRecargaAsync(int cajaId, RegistrarRecargaDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        var valor = ValidarValor(dto.Valor, "El valor de la recarga");
        var movimiento = Mover(caja, TipoMovimientoCaja.Recarga, valor, usuarioId, Nota(dto.Nota), null);
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        return await MovimientoDtoAsync(movimiento.Id, ct);
    }

    public async Task<ResultadoArqueoDto> RegistrarArqueoAsync(int cajaId, RegistrarArqueoDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        if (dto.EfectivoContado < 0 || dto.EfectivoContado > ValorMaximoMovimiento)
            throw new InvalidOperationException("El efectivo contado no es válido.");
        var contado = Math.Round(dto.EfectivoContado, 0);
        var saldoSistema = caja.SaldoActual;
        var diferencia = contado - saldoSistema;
        if (diferencia == 0)
            return new ResultadoArqueoDto(saldoSistema, contado, 0, null);

        var motivo = Nota(dto.Motivo)
            ?? throw new InvalidOperationException($"El efectivo contado no cuadra con el sistema (diferencia de {FormatoPesos.Miles(diferencia)}): escribe el motivo del ajuste.");
        var nota = $"Arqueo: contado {FormatoPesos.Miles(contado)}, sistema {FormatoPesos.Miles(saldoSistema)}. {motivo}";
        var ajuste = Mover(caja, TipoMovimientoCaja.Ajuste, diferencia, usuarioId, Recortar(nota, 500), null);
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        return new ResultadoArqueoDto(saldoSistema, contado, diferencia, await MovimientoDtoAsync(ajuste.Id, ct));
    }

    public async Task<MovimientoCajaDto> AnularMovimientoAsync(int cajaId, int movimientoId, AnularDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        var movimiento = await db.MovimientosCaja.FirstOrDefaultAsync(m => m.Id == movimientoId && m.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el movimiento.");
        if (movimiento.Tipo is not (TipoMovimientoCaja.Recarga or TipoMovimientoCaja.Ajuste))
            throw new InvalidOperationException("Solo se anulan aquí recargas y ajustes. Los giros se anulan desde el giro.");
        if (movimiento.Anulado)
            throw new InvalidOperationException("Ese movimiento ya está anulado.");
        var motivo = Motivo(dto);

        if (caja.SaldoActual - movimiento.Valor < 0)
            throw new InvalidOperationException(
                $"No se puede anular: la caja quedaría en negativo (hay {FormatoPesos.Miles(caja.SaldoActual)} y el movimiento es de {FormatoPesos.Miles(movimiento.Valor)}).");
        caja.SaldoActual -= movimiento.Valor;
        caja.Version = Guid.NewGuid();
        Anular(movimiento, usuarioId, motivo);
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        return await MovimientoDtoAsync(movimiento.Id, ct);
    }

    public async Task<HistorialCajaDto> HistorialAsync(int cajaId, FiltroHistorialCajaDto filtro, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var consulta = db.MovimientosCaja.AsNoTracking().Where(m => m.CajaId == cajaId);
        if (!filtro.IncluirAnulados) consulta = consulta.Where(m => !m.Anulado);
        if (filtro.Desde is { } desde) consulta = consulta.Where(m => m.Fecha >= desde);
        if (filtro.Hasta is { } hasta) consulta = consulta.Where(m => m.Fecha < hasta);
        if (filtro.Tipo is { } tipo) consulta = consulta.Where(m => m.Tipo == tipo);
        if (filtro.BeneficiarioId is { } beneficiarioId) consulta = consulta.Where(m => m.GiroCaja != null && m.GiroCaja.BeneficiarioCajaId == beneficiarioId);
        if (filtro.ConceptoId is { } conceptoId) consulta = consulta.Where(m => m.GiroCaja != null && m.GiroCaja.ConceptoCajaId == conceptoId);
        foreach (var palabra in Palabras(filtro.Texto))
        {
            var numeroGiro = NumeroDeGiro(palabra);
            consulta = consulta.Where(m =>
                (m.Nota != null && m.Nota.ToUpper().Contains(palabra)) ||
                (m.GiroCaja != null && (m.GiroCaja.BeneficiarioCaja.Nombre.Contains(palabra) || m.GiroCaja.BeneficiarioCaja.Cedula.Contains(palabra) ||
                    m.GiroCaja.ConceptoCaja.Nombre.Contains(palabra) || m.GiroCaja.Numero == numeroGiro ||
                    m.GiroCaja.OrdenesCompra.Any(o => o.InstanciaDocumento.NumeroReferencia != null && o.InstanciaDocumento.NumeroReferencia.Contains(palabra)))));
        }

        var total = await consulta.CountAsync(ct);
        var validos = consulta.Where(m => !m.Anulado);
        var entradas = await validos.Where(m => m.Valor > 0).SumAsync(m => (decimal?)m.Valor, ct) ?? 0;
        var salidas = await validos.Where(m => m.Valor < 0).SumAsync(m => (decimal?)m.Valor, ct) ?? 0;
        var tamano = Math.Clamp(filtro.TamanoPagina, 1, 500);
        var pagina = Math.Max(1, filtro.Pagina);
        var movimientos = await ProyectarMovimientos(consulta.OrderByDescending(m => m.Fecha).ThenByDescending(m => m.Id)
            .Skip((pagina - 1) * tamano).Take(tamano)).ToListAsync(ct);
        return new HistorialCajaDto(movimientos, total, entradas, -salidas);
    }

    // ================= Giros =================

    public async Task<IReadOnlyList<OrdenCompraPendientePagoDto>> OrdenesCompraPendientesAsync(int cajaId, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        return await OrdenesEsperandoGiro(caja)
            .OrderBy(i => i.FechaCreacion)
            .Select(i => new OrdenCompraPendientePagoDto(i.Id, i.NumeroReferencia, i.Proveedor, i.Valor ?? 0, i.FechaCreacion, i.PasoActual!.Nombre))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Pestañas Pendientes y Giros (2026-12-03: con los mismos filtros que el historial — fechas, concepto,
    /// estado y texto libre por persona, cédula, concepto, OC, nota o número de giro).
    /// </summary>
    public async Task<GirosCajaPaginaDto> ListarGirosAsync(int cajaId, FiltroGirosCajaDto filtro, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var consulta = db.GirosCaja.AsNoTracking().Where(g => g.CajaId == cajaId);
        if (filtro.SoloPendientes)
            consulta = consulta.Where(g => g.Estado == EstadoGiroCaja.Abierto || g.Estado == EstadoGiroCaja.VueltaPendiente);
        if (filtro.Estado is { } estado) consulta = consulta.Where(g => g.Estado == estado);
        if (filtro.ConceptoId is { } conceptoId) consulta = consulta.Where(g => g.ConceptoCajaId == conceptoId);
        if (filtro.Desde is { } desde) consulta = consulta.Where(g => g.Fecha >= desde);
        if (filtro.Hasta is { } hasta) consulta = consulta.Where(g => g.Fecha < hasta);
        foreach (var palabra in Palabras(filtro.Texto))
        {
            var numeroGiro = NumeroDeGiro(palabra);
            consulta = consulta.Where(g =>
                g.BeneficiarioCaja.Nombre.Contains(palabra) || g.BeneficiarioCaja.Cedula.Contains(palabra) ||
                g.ConceptoCaja.Nombre.Contains(palabra) || g.Numero == numeroGiro ||
                (g.Nota != null && g.Nota.ToUpper().Contains(palabra)) ||
                (g.NotaLegalizacion != null && g.NotaLegalizacion.ToUpper().Contains(palabra)) ||
                g.OrdenesCompra.Any(o => o.InstanciaDocumento.NumeroReferencia != null && o.InstanciaDocumento.NumeroReferencia.Contains(palabra)));
        }

        var total = await consulta.CountAsync(ct);
        var totalEntregado = await consulta.Where(g => g.Estado != EstadoGiroCaja.Anulado).SumAsync(g => (decimal?)g.ValorEntregado, ct) ?? 0;
        var tamano = Math.Clamp(filtro.TamanoPagina, 1, 1000);
        var pagina = Math.Max(1, filtro.Pagina);
        var giros = await consulta
            .Include(g => g.BeneficiarioCaja).Include(g => g.ConceptoCaja).Include(g => g.GiradoPorUsuario)
            .Include(g => g.OrdenesCompra).ThenInclude(o => o.InstanciaDocumento)
            .OrderByDescending(g => g.Numero)
            .Skip((pagina - 1) * tamano).Take(tamano)
            .ToListAsync(ct);
        var ids = giros.Select(g => g.Id).ToList();
        var adjuntos = await db.AdjuntosGirosCaja.AsNoTracking().Where(a => ids.Contains(a.GiroCajaId))
            .GroupBy(a => a.GiroCajaId).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var ahora = Ahora;
        var resumen = giros.Select(g => new GiroCajaResumenDto(g.Id, g.Numero, g.Estado, g.Fecha, g.BeneficiarioCaja.Nombre, g.BeneficiarioCaja.Cedula,
            g.ConceptoCaja.Nombre, g.ValorEntregado, g.ValorLegalizado, g.VueltaPendiente, g.GiradoPorUsuario.Nombre,
            HorasPendiente(g, ahora),
            g.OrdenesCompra.Select(o => $"OC {o.InstanciaDocumento.NumeroReferencia}").ToList(),
            g.Nota, g.NotaLegalizacion, adjuntos.GetValueOrDefault(g.Id))).ToList();
        return new GirosCajaPaginaDto(resumen, total, totalEntregado);
    }

    public async Task<GiroCajaDto> ObtenerGiroAsync(int cajaId, int giroId, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        return await GiroDtoAsync(cajaId, giroId, ct, usuarioId);
    }

    public async Task<GiroCajaDto> CrearGiroAsync(int cajaId, CrearGiroCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var valor = ValidarValor(dto.ValorEntregado, "El valor entregado");
        var beneficiario = await db.BeneficiariosCaja.FirstOrDefaultAsync(b => b.Id == dto.BeneficiarioId, ct)
            ?? throw new InvalidOperationException("Elige la persona a la que se le entrega el dinero.");
        if (!beneficiario.Activo)
            throw new InvalidOperationException($"{beneficiario.Nombre} está inactivo: actívalo antes de girarle.");
        // OC de contado que se pagan con este giro.
        var idsOc = (dto.OrdenesCompraIds ?? []).Distinct().ToList();

        // Con OC el concepto es siempre el fijo de pago de OC; sin OC lo elige quien gira (y no puede ser ese).
        ConceptoCaja concepto;
        if (idsOc.Count > 0)
            concepto = await ConceptoPagoOrdenCompraAsync(cajaId, ct);
        else
        {
            concepto = await db.ConceptosCaja.FirstOrDefaultAsync(c => c.Id == dto.ConceptoId && c.CajaId == cajaId, ct)
                ?? throw new InvalidOperationException("Elige el concepto del giro.");
            if (!concepto.Activo)
                throw new InvalidOperationException($"El concepto \"{concepto.Nombre}\" está inactivo.");
            if (concepto.EsPagoOrdenCompra)
                throw new InvalidOperationException($"El concepto \"{concepto.Nombre}\" es para pagar OC: marca la OC en el giro o elige otro concepto.");
        }
        var ordenes = idsOc.Count == 0
            ? []
            : await db.InstanciasDocumento.Include(i => i.PasoActual).Where(i => idsOc.Contains(i.Id)).ToListAsync(ct);
        if (ordenes.Count != idsOc.Count)
            throw new InvalidOperationException("Alguna de las OC elegidas ya no existe.");
        var esperando = idsOc.Count == 0 ? [] : await OrdenesEsperandoGiro(caja).Where(i => idsOc.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
        foreach (var oc in ordenes)
        {
            if (oc.Empresa != caja.Empresa)
                throw new InvalidOperationException($"La OC {oc.NumeroReferencia} es de {oc.Empresa.Nombre()}: se paga con la caja de esa empresa.");
            if (!esperando.Contains(oc.Id))
                throw new InvalidOperationException($"La OC {oc.NumeroReferencia} no está esperando el pago en efectivo (o ya tiene un giro).");
            if (oc.Valor is not > 0)
                throw new InvalidOperationException($"La OC {oc.NumeroReferencia} no tiene valor.");
        }
        var totalOc = ordenes.Sum(o => o.Valor!.Value);
        if (totalOc > valor)
            throw new InvalidOperationException(
                $"Las OC elegidas suman {FormatoPesos.Miles(totalOc)} y el giro es de {FormatoPesos.Miles(valor)}: el giro tiene que cubrir las OC.");

        var ahora = Ahora;
        var numero = (await db.GirosCaja.Where(g => g.CajaId == cajaId).MaxAsync(g => (int?)g.Numero, ct) ?? 0) + 1;
        var giro = new GiroCaja
        {
            CajaId = cajaId,
            Numero = numero,
            BeneficiarioCajaId = beneficiario.Id,
            ConceptoCajaId = concepto.Id,
            ValorEntregado = valor,
            Nota = Nota(dto.Nota),
            Fecha = ahora,
            GiradoPorUsuarioId = usuarioId
        };
        foreach (var oc in ordenes)
            giro.OrdenesCompra.Add(new GiroCajaOrdenCompra { InstanciaDocumentoId = oc.Id, Valor = oc.Valor!.Value });

        // Con OC se legaliza solo: lo gastado es lo que valen las OC; lo demás es vuelta.
        if (ordenes.Count > 0)
        {
            giro.ValorLegalizado = totalOc;
            giro.FechaLegalizacion = ahora;
            giro.LegalizadoPorUsuarioId = usuarioId;
            giro.NotaLegalizacion = "Pago de " + string.Join(", ", ordenes.Select(o => $"OC {o.NumeroReferencia}"));
            // Las OC traen centavos: si al peso cubren el giro, no queda vuelta por recibir.
            giro.Estado = Pesos(totalOc) >= valor ? EstadoGiroCaja.Cerrado : EstadoGiroCaja.VueltaPendiente;
        }

        db.GirosCaja.Add(giro);
        Mover(caja, TipoMovimientoCaja.Giro, -valor, usuarioId, giro.Nota, giro);
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        if (giro.Estado == EstadoGiroCaja.VueltaPendiente)
            await AvisarVueltaPendienteAsync(caja, giro.Id, ct);
        return await GiroDtoAsync(cajaId, giro.Id, ct, usuarioId);
    }

    public async Task<GiroCajaDto> LegalizarGiroAsync(int cajaId, int giroId, LegalizarGiroCajaDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var giro = await CargarGiroAsync(cajaId, giroId, ct);
        if (giro.Estado == EstadoGiroCaja.VueltaPendiente)
            return await LegalizarGiroOrdenesCompraAsync(caja, giro, dto, usuarioId, ct);
        if (giro.Estado != EstadoGiroCaja.Abierto)
            throw new InvalidOperationException($"El giro #{giro.Numero} ya está legalizado.");
        var (utilizado, vueltas) = ValidarCuadre(giro.ValorEntregado, dto.ValorGastado, dto.ValorVueltas);

        var ahora = Ahora;
        giro.ValorLegalizado = utilizado;
        giro.FechaLegalizacion = ahora;
        giro.LegalizadoPorUsuarioId = usuarioId;
        giro.NotaLegalizacion = Nota(dto.Nota);
        giro.UltimoRecordatorio = null;
        giro.Estado = EstadoGiroCaja.Cerrado;

        // Las vueltas entran a la caja en el mismo momento: el giro queda cerrado y cuadrado.
        if (vueltas > 0)
        {
            giro.ValorVueltasRecibidas += vueltas;
            Mover(caja, TipoMovimientoCaja.Vuelta, vueltas, usuarioId,
                $"Vueltas del giro #{giro.Numero} al legalizar: utilizó {FormatoPesos.Miles(utilizado)} de {FormatoPesos.Miles(giro.ValorEntregado)}", giro);
        }
        else
            caja.Version = Guid.NewGuid();

        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        return await GiroDtoAsync(cajaId, giro.Id, ct, usuarioId);
    }

    /// <summary>
    /// Giro de OC con vuelta pendiente (2026-12-03): al proveedor le cobraron más o menos que la OC, así que la
    /// "vuelta" que falta nunca va a llegar. Se escribe lo que de verdad se pagó por cada OC y las vueltas que
    /// entrega ahora; con lo ya recibido tiene que cuadrar exacto con lo girado. Si algún pago difiere de la OC,
    /// la nota es obligatoria. Lo hace quien gira o el administrador. En WO no se toca nada.
    /// </summary>
    private async Task<GiroCajaDto> LegalizarGiroOrdenesCompraAsync(Caja caja, GiroCaja giro, LegalizarGiroCajaDto dto, int usuarioId, CancellationToken ct)
    {
        var ordenes = await db.GirosCajaOrdenesCompra.Include(o => o.InstanciaDocumento)
            .Where(o => o.GiroCajaId == giro.Id).OrderBy(o => o.InstanciaDocumentoId).ToListAsync(ct);
        if (ordenes.Count == 0)
            throw new InvalidOperationException($"El giro #{giro.Numero} no paga OC: registra la vuelta con \"Recibir vuelta\".");
        var pagos = dto.PagosOc ?? [];
        if (pagos.Count != ordenes.Count || pagos.Select(p => p.InstanciaDocumentoId).Distinct().Count() != ordenes.Count
            || ordenes.Any(o => pagos.All(p => p.InstanciaDocumentoId != o.InstanciaDocumentoId)))
            throw new InvalidOperationException("Escribe lo que se pagó por cada una de las OC del giro.");
        decimal Pagado(GiroCajaOrdenCompra o) => pagos.First(p => p.InstanciaDocumentoId == o.InstanciaDocumentoId).ValorPagado;
        // 0 = el vale no se usó (no se compró esa OC; 2026-12-07): la plata vuelve como vueltas y la nota es obligatoria.
        foreach (var o in ordenes)
            ValidarValor(Pagado(o), $"Lo pagado por la OC {o.InstanciaDocumento.NumeroReferencia}", permitirCero: true);
        // Otros gastos (no son de las OC): concepto activo de esta caja (no el de pago de OC) y valor en pesos.
        var otros = dto.OtrosGastos ?? [];
        if (otros.Count > 20)
            throw new InvalidOperationException("Son demasiados gastos adicionales en un solo giro.");
        var idsConceptos = otros.Select(o => o.ConceptoCajaId).Distinct().ToList();
        var conceptos = idsConceptos.Count == 0 ? [] : await db.ConceptosCaja.AsNoTracking()
            .Where(c => idsConceptos.Contains(c.Id) && c.CajaId == caja.Id).ToListAsync(ct);
        foreach (var gasto in otros)
        {
            var concepto = conceptos.FirstOrDefault(c => c.Id == gasto.ConceptoCajaId)
                ?? throw new InvalidOperationException("Elige el concepto de cada gasto adicional.");
            if (!concepto.Activo || concepto.EsPagoOrdenCompra)
                throw new InvalidOperationException($"El concepto \"{concepto.Nombre}\" no se puede usar para un gasto adicional.");
            ValidarValor(gasto.Valor, $"El gasto de {concepto.Nombre}");
        }
        var nota = Nota(dto.Nota);
        if (otros.Count > 0 && nota is null)
            throw new InvalidOperationException("Hay gastos que no son de las OC: escribe en la nota en qué se usó esa plata.");
        // Las OC de WO traen centavos (p. ej. 186.999,19): lo pagado va en pesos y solo es diferencia si cambia el peso.
        var conDiferencia = ordenes.Where(o => Pagado(o) != Pesos(o.Valor)).ToList();
        if (conDiferencia.Count > 0 && nota is null)
            throw new InvalidOperationException(
                $"Lo pagado por {string.Join(", ", conDiferencia.Select(o => $"OC {o.InstanciaDocumento.NumeroReferencia}"))} " +
                "no es el valor de la OC: escribe en la nota el motivo de la diferencia.");

        var utilizado = ordenes.Sum(Pagado) + otros.Sum(o => o.Valor);
        var nuevas = dto.ValorVueltas ?? throw new InvalidOperationException("Escribe las vueltas que entrega ahora (0 si ya no hay más).");
        if (nuevas < 0 || nuevas != Math.Round(nuevas, 0))
            throw new InvalidOperationException("Las vueltas no son válidas (en pesos, sin centavos).");
        ValidarCuadre(giro.ValorEntregado, utilizado, giro.ValorVueltasRecibidas + nuevas);

        var ahoraLegaliza = Ahora;
        foreach (var o in ordenes)
        {
            o.ValorPagado = Pagado(o) == o.Valor ? null : Pagado(o);
            // 2026-12-18: lo pagado en 0 = se ratifica que la plata de esa OC no se usó → la OC queda libre para otro giro.
            o.FechaLiberacion = o.Liberada ? ahoraLegaliza : null;
            o.LiberadaPorUsuarioId = o.Liberada ? usuarioId : null;
            o.MotivoLiberacion = o.Liberada ? nota : null;
        }
        var liberadas = ordenes.Where(o => o.Liberada).Select(o => o.InstanciaDocumentoId).ToList();
        foreach (var gasto in otros)
            db.GastosAdicionalesGirosCaja.Add(new GastoAdicionalGiroCaja { GiroCajaId = giro.Id, ConceptoCajaId = gasto.ConceptoCajaId, Valor = gasto.Valor });
        var ocs = "Pago de " + string.Join(", ", ordenes.Select(o => $"OC {o.InstanciaDocumento.NumeroReferencia}"));
        giro.ValorLegalizado = utilizado;
        giro.FechaLegalizacion = Ahora;
        giro.LegalizadoPorUsuarioId = usuarioId;
        giro.NotaLegalizacion = nota is null ? ocs : $"{ocs}. {nota}";
        giro.UltimoRecordatorio = null;
        giro.Estado = EstadoGiroCaja.Cerrado;
        if (nuevas > 0)
        {
            giro.ValorVueltasRecibidas += nuevas;
            Mover(caja, TipoMovimientoCaja.Vuelta, nuevas, usuarioId, $"Vueltas del giro #{giro.Numero} al legalizar lo pagado por las OC", giro);
        }
        else
            caja.Version = Guid.NewGuid();

        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        if (liberadas.Count > 0)
            await AvisarOcLiberadasAsync(caja, giro.Id, liberadas, usuarioId, ct);
        return await GiroDtoAsync(caja.Id, giro.Id, ct, usuarioId);
    }

    /// <summary>
    /// 2026-12-18 (pedido del usuario): "que esa OC se pueda llamar en otro recibo si se ratifica que la plata no fue
    /// utilizada en esa OC". Para el giro de OC que ya quedó CERRADO (p. ej. girado por el valor exacto, que se cierra
    /// solo y nunca pasa por "Legalizar con lo pagado"). Solo el administrador de la caja, con motivo: lo pagado por esa
    /// OC queda en 0, esa plata vuelve a la caja como vuelta del giro y la OC vuelve a esperar giro. El resto del giro
    /// no cambia. En WO no se toca nada.
    /// </summary>
    public async Task<GiroCajaDto> MarcarOcNoUsadaAsync(int cajaId, int giroId, int instanciaDocumentoId, AnularDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        var giro = await db.GirosCaja
            .Include(g => g.OrdenesCompra).ThenInclude(o => o.InstanciaDocumento)
            .FirstOrDefaultAsync(g => g.Id == giroId && g.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el giro.");
        var motivo = Motivo(dto);
        var o = giro.OrdenesCompra.FirstOrDefault(x => x.InstanciaDocumentoId == instanciaDocumentoId)
            ?? throw new KeyNotFoundException("Esa OC no está en este giro.");
        var oc = $"OC {o.InstanciaDocumento.NumeroReferencia}";
        if (giro.Estado == EstadoGiroCaja.VueltaPendiente)
            throw new InvalidOperationException($"El giro #{giro.Numero} tiene vuelta pendiente: usa \"Legalizar con lo pagado\" y pon 0 en la {oc}.");
        if (giro.Estado != EstadoGiroCaja.Cerrado)
            throw new InvalidOperationException($"El giro #{giro.Numero} no está cerrado.");
        if (o.Liberada)
            throw new InvalidOperationException($"La {oc} ya está marcada como no usada en este giro.");
        if (!await EnPasoDeGiroAsync(caja.Empresa, o.InstanciaDocumento, ct))
            throw new InvalidOperationException($"La {oc} ya se aprobó con este giro: no se puede marcar como no usada.");

        var pagado = o.ValorPagado ?? o.Valor;
        var devolver = Pesos(pagado);
        o.ValorPagado = 0;
        o.FechaLiberacion = Ahora;
        o.LiberadaPorUsuarioId = usuarioId;
        o.MotivoLiberacion = motivo;
        giro.ValorLegalizado = Math.Max(0, (giro.ValorLegalizado ?? 0) - pagado);
        if (devolver > 0)
        {
            giro.ValorVueltasRecibidas += devolver;
            Mover(caja, TipoMovimientoCaja.Vuelta, devolver, usuarioId, Recortar($"Giro #{giro.Numero}: la {oc} no se usó. {motivo}", 500), giro);
        }
        else
            caja.Version = Guid.NewGuid();
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        await AvisarOcLiberadasAsync(caja, giro.Id, [o.InstanciaDocumentoId], usuarioId, ct);
        return await GiroDtoAsync(cajaId, giro.Id, ct, usuarioId);
    }

    /// <summary>¿La OC sigue sin aprobar, parada en el paso de quien gira la caja?</summary>
    private async Task<bool> EnPasoDeGiroAsync(Empresa empresa, InstanciaDocumento oc, CancellationToken ct)
    {
        if (oc.Estado != EstadoInstanciaDocumento.EnProceso || oc.PasoActualId is not int paso) return false;
        return await db.PasosFlujo.AsNoTracking().Where(p => p.Id == paso).Where(ReglaGiroCaja.PasoDeGiro(empresa)).AnyAsync(ct);
    }

    /// <summary>
    /// Cuadre restrictivo de la legalización (2026-12-03, pedido del usuario): lo utilizado no pasa de lo
    /// girado, las vueltas se escriben ahí mismo y utilizado + vueltas tiene que dar exacto lo girado.
    /// </summary>
    public static (decimal Utilizado, decimal Vueltas) ValidarCuadre(decimal girado, decimal utilizado, decimal? vueltas)
    {
        if (utilizado < 0 || utilizado > ValorMaximoMovimiento || utilizado != Math.Round(utilizado, 0))
            throw new InvalidOperationException("El valor utilizado no es válido (en pesos, sin centavos).");
        if (utilizado > girado)
            throw new InvalidOperationException(
                $"Lo utilizado ({FormatoPesos.Miles(utilizado)}) no puede ser mayor que lo girado ({FormatoPesos.Miles(girado)}).");
        if (vueltas is not { } v)
            throw new InvalidOperationException("Escribe las vueltas que entrega la persona (0 si utilizó todo).");
        if (v < 0 || v != Math.Round(v, 0))
            throw new InvalidOperationException("Las vueltas no son válidas (en pesos, sin centavos).");
        var suma = utilizado + v;
        if (suma != girado)
        {
            var diferencia = girado - suma;
            throw new InvalidOperationException(
                $"No cuadra: utilizado {FormatoPesos.Miles(utilizado)} + vueltas {FormatoPesos.Miles(v)} = {FormatoPesos.Miles(suma)}, " +
                $"y se giraron {FormatoPesos.Miles(girado)}. " +
                (diferencia > 0 ? $"Faltan {FormatoPesos.Miles(diferencia)}." : $"Sobran {FormatoPesos.Miles(-diferencia)}."));
        }
        return (utilizado, v);
    }

    /// <summary>Un solo archivo (versión anterior de la pantalla): queda como un adjunto más del giro.</summary>
    public Task<GiroCajaDto> SubirSoporteAsync(int cajaId, int giroId, string nombreArchivo, string? contentType, Stream contenido, int usuarioId, CancellationToken ct = default) =>
        AgregarAdjuntosAsync(cajaId, giroId, EtapaAdjuntoGiroCaja.Soporte, [new ArchivoGiroCajaDto(nombreArchivo, contentType, contenido)], usuarioId, ct);

    /// <summary>Versión anterior de la pantalla: abre el primer adjunto del giro.</summary>
    public async Task<(Stream Contenido, string NombreArchivo, string ContentType)> AbrirSoporteAsync(int cajaId, int giroId, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var primero = await db.AdjuntosGirosCaja.AsNoTracking().Where(a => a.GiroCajaId == giroId && a.GiroCaja.CajaId == cajaId)
            .OrderBy(a => a.Id).FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Este giro no tiene soporte.");
        return (await almacenamiento.AbrirAsync(primero.RutaArchivo, ct), primero.NombreArchivo, primero.ContentType);
    }

    /// <summary>
    /// Varias fotos y/o archivos a la vez (2026-12-03). Se valida TODO antes de guardar el primero: si uno
    /// no sirve no queda ninguno a medias.
    /// </summary>
    public async Task<GiroCajaDto> AgregarAdjuntosAsync(int cajaId, int giroId, EtapaAdjuntoGiroCaja etapa, IReadOnlyList<ArchivoGiroCajaDto> archivos, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var giro = await CargarGiroAsync(cajaId, giroId, ct);
        if (giro.Estado == EstadoGiroCaja.Anulado)
            throw new InvalidOperationException("El giro está anulado.");
        if (!Enum.IsDefined(etapa))
            throw new InvalidOperationException("Tipo de soporte no válido.");
        if (etapa == EtapaAdjuntoGiroCaja.Legalizacion && giro.ValorLegalizado is null)
            throw new InvalidOperationException($"El giro #{giro.Numero} todavía no está legalizado.");
        if (archivos.Count == 0)
            throw new InvalidOperationException("Elige al menos un archivo.");
        if (archivos.Count > MaximoArchivosPorCarga)
            throw new InvalidOperationException($"Se pueden subir hasta {MaximoArchivosPorCarga} archivos a la vez.");

        var listos = new List<(string Nombre, string Tipo, MemoryStream Contenido)>();
        try
        {
            foreach (var archivo in archivos)
            {
                var nombre = Path.GetFileName(string.IsNullOrWhiteSpace(archivo.NombreArchivo) ? "soporte" : archivo.NombreArchivo);
                var tipo = (archivo.ContentType ?? "").ToLowerInvariant();
                if (!(tipo.StartsWith("image/") || TiposArchivoPermitidos.Contains(tipo)))
                    throw new InvalidOperationException($"\"{nombre}\": solo se aceptan fotos, PDF, Word o Excel.");
                var memoria = new MemoryStream();
                listos.Add((nombre, tipo, memoria));
                await archivo.Contenido.CopyToAsync(memoria, ct);
                if (memoria.Length == 0) throw new InvalidOperationException($"\"{nombre}\" está vacío.");
                if (memoria.Length > TamanoMaximoSoporte) throw new InvalidOperationException($"\"{nombre}\" pesa más de 15 MB.");
                memoria.Position = 0;
            }

            var ahora = Ahora;
            foreach (var (nombre, tipo, contenido) in listos)
            {
                var ruta = await almacenamiento.GuardarAsync($"caja-{cajaId}-giro-{giro.Numero}-{nombre}", contenido, ct);
                db.AdjuntosGirosCaja.Add(new AdjuntoGiroCaja
                {
                    GiroCajaId = giro.Id,
                    Etapa = etapa,
                    NombreArchivo = Recortar(nombre, 300),
                    RutaArchivo = ruta,
                    ContentType = Recortar(tipo, 150),
                    TamanoBytes = contenido.Length,
                    Fecha = ahora,
                    SubidoPorUsuarioId = usuarioId
                });
            }
            await GuardarAsync(ct);
        }
        finally
        {
            foreach (var (_, _, contenido) in listos) contenido.Dispose();
        }
        return await GiroDtoAsync(cajaId, giro.Id, ct, usuarioId);
    }

    public async Task<(Stream Contenido, string NombreArchivo, string ContentType)> AbrirAdjuntoAsync(int cajaId, int giroId, int adjuntoId, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var adjunto = await db.AdjuntosGirosCaja.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == adjuntoId && a.GiroCajaId == giroId && a.GiroCaja.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el archivo.");
        return (await almacenamiento.AbrirAsync(adjunto.RutaArchivo, ct), adjunto.NombreArchivo, adjunto.ContentType);
    }

    /// <summary>Quitar un archivo subido por error: solo el administrador de la caja.</summary>
    public async Task<GiroCajaDto> EliminarAdjuntoAsync(int cajaId, int giroId, int adjuntoId, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: true, ct);
        var adjunto = await db.AdjuntosGirosCaja.Include(a => a.GiroCaja)
            .FirstOrDefaultAsync(a => a.Id == adjuntoId && a.GiroCajaId == giroId && a.GiroCaja.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el archivo.");
        if (adjunto.GiroCaja.Estado == EstadoGiroCaja.Anulado)
            throw new InvalidOperationException("El giro está anulado.");
        db.AdjuntosGirosCaja.Remove(adjunto);
        await GuardarAsync(ct);
        return await GiroDtoAsync(cajaId, giroId, ct, usuarioId);
    }

    public async Task<GiroCajaDto> RecibirVueltaAsync(int cajaId, int giroId, RecibirVueltaDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, _, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var giro = await CargarGiroAsync(cajaId, giroId, ct);
        if (giro.Estado != EstadoGiroCaja.VueltaPendiente)
            throw new InvalidOperationException($"El giro #{giro.Numero} no tiene vueltas pendientes.");
        var valor = ValidarValor(dto.Valor, "El valor de la vuelta");
        var pendiente = giro.VueltaPendiente;
        // La vuelta pendiente puede traer centavos (OC de WO): se recibe al peso.
        if (valor > Pesos(pendiente))
            throw new InvalidOperationException($"La vuelta pendiente del giro #{giro.Numero} es de {FormatoPesos.Miles(Pesos(pendiente))}.");

        giro.ValorVueltasRecibidas += valor;
        Mover(caja, TipoMovimientoCaja.Vuelta, valor, usuarioId, Nota(dto.Nota) ?? $"Vuelta del giro #{giro.Numero}", giro);
        if (Pesos(giro.VueltaPendiente) == 0)
            giro.Estado = EstadoGiroCaja.Cerrado;
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        return await GiroDtoAsync(cajaId, giro.Id, ct, usuarioId);
    }

    public async Task<GiroCajaDto> AnularGiroAsync(int cajaId, int giroId, AnularDto dto, int usuarioId, CancellationToken ct = default)
    {
        var (caja, admin, _) = await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var giro = await db.GirosCaja
            .Include(g => g.Movimientos)
            .Include(g => g.OrdenesCompra).ThenInclude(o => o.InstanciaDocumento).ThenInclude(i => i.PasoActual)
            .FirstOrDefaultAsync(g => g.Id == giroId && g.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el giro.");
        var motivo = Motivo(dto);
        if (giro.Estado == EstadoGiroCaja.Anulado)
            throw new InvalidOperationException("El giro ya está anulado.");
        // 2026-12-03: quien giró puede anular/corregir SUS giros dentro del plazo de la caja; el administrador, siempre.
        if (!admin)
        {
            if (giro.GiradoPorUsuarioId != usuarioId)
                throw new UnauthorizedAccessException($"Solo el administrador de la {caja.Nombre} o quien hizo el giro #{giro.Numero} lo puede anular.");
            if (!DentroDelPlazo(caja, giro))
                throw new UnauthorizedAccessException(caja.HorasCorreccionGirador == 0
                    ? $"Solo el administrador de la {caja.Nombre} puede anular giros."
                    : $"Pasaron más de {caja.HorasCorreccionGirador} horas desde el giro #{giro.Numero}: ya solo lo puede anular el administrador de la caja.");
        }
        // 2026-12-03 (pedido del usuario): también se anula un giro ya legalizado o con vueltas, para
        // corregir valores mal ingresados. Se reversan todos sus movimientos (giro y vueltas) y queda el
        // rastro en el historial; editar valores no se permite. El candado de la OC aprobada se mantiene.
        // Ya se aprobó si salió del paso del rol que gira la caja (o terminó el flujo).
        var pasosDeGiro = await db.PasosFlujo.AsNoTracking().Where(ReglaGiroCaja.PasoDeGiro(caja.Empresa)).Select(p => p.Id).ToListAsync(ct);
        // Las OC liberadas (su plata no se usó) ya no dependen de este giro: pudieron pagarse y aprobarse con otro.
        var ocAvanzada = giro.OrdenesCompra.Where(o => !o.Liberada).FirstOrDefault(o =>
            o.InstanciaDocumento.Estado != EstadoInstanciaDocumento.EnProceso || o.InstanciaDocumento.PasoActualId is not int pasoOc || !pasosDeGiro.Contains(pasoOc));
        if (ocAvanzada is not null)
            throw new InvalidOperationException($"La OC {ocAvanzada.InstanciaDocumento.NumeroReferencia} ya se aprobó con este giro: no se puede anular.");

        // El efectivo vuelve a la caja.
        foreach (var movimiento in giro.Movimientos.Where(m => !m.Anulado))
        {
            caja.SaldoActual -= movimiento.Valor;
            Anular(movimiento, usuarioId, motivo);
        }
        caja.Version = Guid.NewGuid();
        giro.Estado = EstadoGiroCaja.Anulado;
        giro.FechaAnulacion = Ahora;
        giro.AnuladoPorUsuarioId = usuarioId;
        giro.MotivoAnulacion = motivo;
        await GuardarAsync(ct);
        await RevisarSaldoBajoAsync(caja, ct);
        if (!admin)
            await AvisarAnulacionAsync(caja, giro.Id, usuarioId, ct);
        return await GiroDtoAsync(cajaId, giro.Id, ct, usuarioId);
    }

    public async Task<(byte[] Pdf, string NombreArchivo)> GenerarPdfGiroAsync(int cajaId, int giroId, int usuarioId, CancellationToken ct = default)
    {
        await CargarCajaAsync(cajaId, usuarioId, exigirAdministrador: false, ct);
        var giro = await GiroDtoAsync(cajaId, giroId, ct, usuarioId);
        var pdf = GiroCajaPdfGenerador.Generar(giro);
        return (pdf, $"Giro-caja-{giro.Empresa.Nombre()}-{giro.Numero}.pdf");
    }

    // ================= Recordatorios =================

    public async Task<int> EnviarRecordatoriosAsync(CancellationToken ct = default)
    {
        var ahora = Ahora;
        var limite = ahora.AddHours(-HorasEntreRecordatorios);
        var pendientes = await db.GirosCaja
            .Include(g => g.Caja).Include(g => g.BeneficiarioCaja).Include(g => g.ConceptoCaja)
            .Include(g => g.OrdenesCompra).ThenInclude(o => o.InstanciaDocumento)
            .Where(g => (g.Estado == EstadoGiroCaja.Abierto && g.Fecha <= limite) ||
                        (g.Estado == EstadoGiroCaja.VueltaPendiente && g.FechaLegalizacion <= limite))
            .Where(g => g.UltimoRecordatorio == null || g.UltimoRecordatorio <= limite)
            .ToListAsync(ct);
        if (pendientes.Count == 0) return 0;

        // Un solo correo por caja con todos sus pendientes (no uno por giro).
        foreach (var grupo in pendientes.GroupBy(g => g.Caja))
        {
            var caja = grupo.Key;
            var filas = new StringBuilder();
            foreach (var g in grupo.OrderBy(g => g.Numero))
            {
                var que = g.Estado == EstadoGiroCaja.Abierto
                    ? $"sin legalizar ({FormatoPesos.Miles(g.ValorEntregado)} entregados)"
                    : $"debe <strong>{FormatoPesos.Miles(g.VueltaPendiente)}</strong> de vuelta";
                var oc = g.OrdenesCompra.Count == 0 ? "" : " — " + string.Join(", ", g.OrdenesCompra.Select(o => $"OC {o.InstanciaDocumento.NumeroReferencia}"));
                filas.Append($"<li>Giro #{g.Numero} — {H(g.BeneficiarioCaja.Nombre)} ({H(g.ConceptoCaja.Nombre)}{oc}): {que}, hace {(int)HorasPendiente(g, ahora)} horas.</li>");
            }
            var asunto = $"[Jimaco Aprobaciones] {caja.Nombre}: {grupo.Count()} giro(s) pendiente(s) de legalizar o de vueltas";
            var cuerpo = $"<p>En la <strong>{H(caja.Nombre)}</strong> hay giros pendientes de hace más de {HorasEntreRecordatorios:0} horas:</p><ul>{filas}</ul>";
            await AvisarResponsablesAsync(caja, asunto, cuerpo, ct);
            foreach (var g in grupo) g.UltimoRecordatorio = ahora;
        }
        await db.SaveChangesAsync(ct);
        return pendientes.Count;
    }

    // ================= Avisos =================

    private bool DentroDelPlazo(Caja caja, GiroCaja giro) =>
        caja.HorasCorreccionGirador > 0 && Ahora - giro.Fecha <= TimeSpan.FromHours(caja.HorasCorreccionGirador);

    /// <summary>Un girador anuló un giro: se avisa a los administradores de la caja.</summary>
    private async Task AvisarAnulacionAsync(Caja caja, int giroId, int usuarioId, CancellationToken ct)
    {
        var giro = await db.GirosCaja.AsNoTracking()
            .Include(g => g.BeneficiarioCaja).Include(g => g.ConceptoCaja)
            .FirstAsync(g => g.Id == giroId, ct);
        var quien = await db.Usuarios.AsNoTracking().Where(u => u.Id == usuarioId).Select(u => u.Nombre).FirstOrDefaultAsync(ct) ?? "Un girador";
        var asunto = $"[Jimaco Aprobaciones] {caja.Nombre}: {quien} anuló el giro #{giro.Numero} ({FormatoPesos.Miles(giro.ValorEntregado)})";
        var cuerpo = $"""
            <p><strong>{H(quien)}</strong> anuló el giro <strong>#{giro.Numero}</strong> de la {H(caja.Nombre)}:
            {FormatoPesos.Miles(giro.ValorEntregado)} entregados a {H(giro.BeneficiarioCaja.Nombre)} ({H(giro.ConceptoCaja.Nombre)}).</p>
            <p>Motivo: <em>{H(giro.MotivoAnulacion)}</em></p>
            <p>El efectivo volvió a la caja. Si lo está corrigiendo, el giro nuevo aparece en la caja.</p>
            """;
        await AvisarResponsablesAsync(caja, asunto, cuerpo, ct, soloAdministradores: true);
    }

    /// <summary>OC cuya plata no se usó y quedaron libres para otro giro: se avisa a los administradores de la caja.</summary>
    private async Task AvisarOcLiberadasAsync(Caja caja, int giroId, IReadOnlyList<int> ocIds, int usuarioId, CancellationToken ct)
    {
        var giro = await db.GirosCaja.AsNoTracking().Include(g => g.BeneficiarioCaja).FirstAsync(g => g.Id == giroId, ct);
        var ordenes = await db.GirosCajaOrdenesCompra.AsNoTracking().Include(o => o.InstanciaDocumento)
            .Where(o => o.GiroCajaId == giroId && ocIds.Contains(o.InstanciaDocumentoId)).ToListAsync(ct);
        var quien = await db.Usuarios.AsNoTracking().Where(u => u.Id == usuarioId).Select(u => u.Nombre).FirstOrDefaultAsync(ct) ?? "Alguien";
        var lista = string.Join(", ", ordenes.Select(o => $"OC {o.InstanciaDocumento.NumeroReferencia}"));
        var asunto = $"[Jimaco Aprobaciones] {caja.Nombre}: {lista} del giro #{giro.Numero} no se usó y queda libre para otro giro";
        var filas = string.Concat(ordenes.Select(o =>
            $"<li>OC {H(o.InstanciaDocumento.NumeroReferencia)} · {H(o.InstanciaDocumento.Proveedor)} · {FormatoPesos.Miles(o.Valor)}</li>"));
        var cuerpo = $"""
            <p><strong>{H(quien)}</strong> ratificó que la plata de estas OC del giro <strong>#{giro.Numero}</strong>
            ({H(giro.BeneficiarioCaja.Nombre)}) de la {H(caja.Nombre)} <strong>no se usó</strong>:</p>
            <ul>{filas}</ul>
            <p>Motivo: <em>{H(ordenes.FirstOrDefault()?.MotivoLiberacion)}</em></p>
            <p>Esa plata volvió a la caja y las OC se pueden pagar en otro giro.</p>
            """;
        await AvisarResponsablesAsync(caja, asunto, cuerpo, ct, soloAdministradores: true);
    }

    private async Task AvisarVueltaPendienteAsync(Caja caja, int giroId, CancellationToken ct)
    {
        var giro = await db.GirosCaja.AsNoTracking()
            .Include(g => g.BeneficiarioCaja).Include(g => g.ConceptoCaja)
            .Include(g => g.OrdenesCompra).ThenInclude(o => o.InstanciaDocumento)
            .FirstAsync(g => g.Id == giroId, ct);
        var oc = giro.OrdenesCompra.Count == 0
            ? ""
            : $" para pagar {string.Join(", ", giro.OrdenesCompra.Select(o => $"OC {o.InstanciaDocumento.NumeroReferencia} ({FormatoPesos.Miles(o.Valor)})"))}";
        var asunto = $"[Jimaco Aprobaciones] {caja.Nombre}: esperando {FormatoPesos.Miles(giro.VueltaPendiente)} de vuelta del giro #{giro.Numero}";
        var cuerpo = $"""
            <p>Al giro <strong>#{giro.Numero}</strong> de la {H(caja.Nombre)} se le entregaron
            <strong>{FormatoPesos.Miles(giro.ValorEntregado)}</strong> a {H(giro.BeneficiarioCaja.Nombre)}{oc}, y se gastaron
            {FormatoPesos.Miles(giro.ValorLegalizado ?? 0)}.</p>
            <p>Está pendiente la vuelta de <strong>{FormatoPesos.Miles(giro.VueltaPendiente)}</strong>.</p>
            """;
        await AvisarResponsablesAsync(caja, asunto, cuerpo, ct);
    }

    private async Task RevisarSaldoBajoAsync(Caja caja, CancellationToken ct)
    {
        var bajo = caja.SaldoMinimoAlerta > 0 && caja.SaldoActual < caja.SaldoMinimoAlerta;
        if (bajo == caja.AvisoSaldoBajoEnviado) return;
        caja.AvisoSaldoBajoEnviado = bajo;
        await db.SaveChangesAsync(ct);
        if (!bajo) return;

        var asunto = $"[Jimaco Aprobaciones] {caja.Nombre}: hay que recargar (quedan {FormatoPesos.Miles(caja.SaldoActual)})";
        var cuerpo = $"""
            <p>El efectivo de la <strong>{H(caja.Nombre)}</strong> bajó a <strong>{FormatoPesos.Miles(caja.SaldoActual)}</strong>,
            por debajo del mínimo de {FormatoPesos.Miles(caja.SaldoMinimoAlerta)}.</p>
            <p>Para llegar al tope ({FormatoPesos.Miles(caja.Tope)}) faltan <strong>{FormatoPesos.Miles(Math.Max(0, caja.Tope - caja.SaldoActual))}</strong>.</p>
            """;
        await AvisarResponsablesAsync(caja, asunto, cuerpo, ct, soloAdministradores: true);
    }

    private async Task AvisarResponsablesAsync(Caja caja, string asunto, string cuerpo, CancellationToken ct, bool soloAdministradores = false)
    {
        var esJimaco = caja.Empresa == Empresa.Jimaco;
        var usuarios = await db.UsuarioRoles.AsNoTracking()
            .Where(ur => ur.Usuario.Activo && ur.Rol.Activo)
            .Where(ur => esJimaco
                ? ur.Rol.PuedeAdministrarCajaJimaco || (!soloAdministradores && ur.Rol.PuedeGirarCajaJimaco)
                : ur.Rol.PuedeAdministrarCajaFerrealiados || (!soloAdministradores && ur.Rol.PuedeGirarCajaFerrealiados))
            .Select(ur => ur.UsuarioId)
            .Distinct()
            .ToListAsync(ct);
        foreach (var usuarioId in usuarios)
        {
            try
            {
                await notificaciones.NotificarHtmlAsync(null, usuarioId, asunto, cuerpo, $"/cajas/{caja.Id}", ct);
            }
            catch (Exception ex)
            {
                // El aviso nunca tumba el movimiento, que ya quedó guardado.
                log.LogWarning(ex, "No se pudo avisar al usuario {UsuarioId} sobre la caja {CajaId}.", usuarioId, caja.Id);
            }
        }
    }

    // ================= Apoyo =================

    private DateTime Ahora => reloj.GetUtcNow().UtcDateTime;

    private sealed record PermisosCaja(bool AdminJimaco, bool GiraJimaco, bool AdminFerrealiados, bool GiraFerrealiados)
    {
        public (bool Admin, bool Girador) Para(Empresa empresa) => empresa == Empresa.Ferrealiados
            ? (AdminFerrealiados, AdminFerrealiados || GiraFerrealiados)
            : (AdminJimaco, AdminJimaco || GiraJimaco);

        public bool Alguna => AdminJimaco || GiraJimaco || AdminFerrealiados || GiraFerrealiados;
    }

    private async Task<PermisosCaja> PermisosAsync(int usuarioId, CancellationToken ct)
    {
        var roles = await db.UsuarioRoles.AsNoTracking()
            .Where(ur => ur.UsuarioId == usuarioId && ur.Usuario.Activo && ur.Rol.Activo)
            .Select(ur => new { ur.Rol.PuedeAdministrarCajaJimaco, ur.Rol.PuedeGirarCajaJimaco, ur.Rol.PuedeAdministrarCajaFerrealiados, ur.Rol.PuedeGirarCajaFerrealiados })
            .ToListAsync(ct);
        return new PermisosCaja(roles.Any(r => r.PuedeAdministrarCajaJimaco), roles.Any(r => r.PuedeGirarCajaJimaco),
            roles.Any(r => r.PuedeAdministrarCajaFerrealiados), roles.Any(r => r.PuedeGirarCajaFerrealiados));
    }

    private async Task ExigirAlgunaCajaAsync(int usuarioId, CancellationToken ct)
    {
        if (!(await PermisosAsync(usuarioId, ct)).Alguna)
            throw new UnauthorizedAccessException("No tenés permiso sobre ninguna caja.");
    }

    private async Task<(Caja Caja, bool Admin, bool Girador)> CargarCajaAsync(int cajaId, int usuarioId, bool exigirAdministrador, CancellationToken ct)
    {
        var caja = await db.Cajas.Include(c => c.ActualizadoPorUsuario).FirstOrDefaultAsync(c => c.Id == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró la caja.");
        var (admin, girador) = (await PermisosAsync(usuarioId, ct)).Para(caja.Empresa);
        if (!girador)
            throw new UnauthorizedAccessException($"No tenés permiso sobre la {caja.Nombre}.");
        if (exigirAdministrador && !admin)
            throw new UnauthorizedAccessException($"Solo el administrador de la {caja.Nombre} puede hacer esto.");
        return (caja, admin, girador);
    }

    private async Task<GiroCaja> CargarGiroAsync(int cajaId, int giroId, CancellationToken ct) =>
        await db.GirosCaja.FirstOrDefaultAsync(g => g.Id == giroId && g.CajaId == cajaId, ct)
        ?? throw new KeyNotFoundException("No se encontró el giro.");

    /// <summary>
    /// OC de la caja que están esperando giro (en el paso del rol que gira, con "Exigir giro" encendido) y
    /// todavía no tienen uno vigente. Apagado = ninguna.
    /// </summary>
    private IQueryable<InstanciaDocumento> OrdenesEsperandoGiro(Caja caja) =>
        caja.ExigirGiroDesde is null
            ? db.InstanciasDocumento.AsNoTracking().Where(_ => false)
            : ReglaGiroCaja.OrdenesEnPasoDeGiro(db, caja.Empresa)
                .Where(i => !ReglaGiroCaja.PagosVigentes(db).Any(o => o.InstanciaDocumentoId == i.Id));

    /// <summary>Aplica un movimiento con signo a la caja. Nunca deja la caja en negativo.</summary>
    private MovimientoCaja Mover(Caja caja, TipoMovimientoCaja tipo, decimal valorConSigno, int usuarioId, string? nota, GiroCaja? giro)
    {
        if (caja.SaldoActual + valorConSigno < 0)
            throw new InvalidOperationException(
                $"No hay suficiente efectivo en la caja: hay {FormatoPesos.Miles(caja.SaldoActual)} y se necesitan {FormatoPesos.Miles(-valorConSigno)}.");
        caja.SaldoActual += valorConSigno;
        caja.Version = Guid.NewGuid();
        var movimiento = new MovimientoCaja
        {
            Caja = caja,
            Tipo = tipo,
            Valor = valorConSigno,
            SaldoDespues = caja.SaldoActual,
            Fecha = Ahora,
            UsuarioId = usuarioId,
            Nota = nota,
            GiroCaja = giro
        };
        db.MovimientosCaja.Add(movimiento);
        return movimiento;
    }

    private void Anular(MovimientoCaja movimiento, int usuarioId, string motivo)
    {
        movimiento.Anulado = true;
        movimiento.FechaAnulacion = Ahora;
        movimiento.AnuladoPorUsuarioId = usuarioId;
        movimiento.MotivoAnulacion = motivo;
    }

    private async Task GuardarAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new InvalidOperationException("Otra persona movió la caja al mismo tiempo. Vuelve a cargar e intenta de nuevo.");
        }
    }

    private async Task<CajaResumenDto> ResumenAsync(Caja caja, bool admin, bool girador, CancellationToken ct)
    {
        var abiertos = await db.GirosCaja.AsNoTracking().Where(g => g.CajaId == caja.Id && g.Estado == EstadoGiroCaja.Abierto)
            .GroupBy(_ => 1).Select(x => new { N = x.Count(), V = x.Sum(g => g.ValorEntregado) }).FirstOrDefaultAsync(ct);
        var conVuelta = await db.GirosCaja.AsNoTracking().Where(g => g.CajaId == caja.Id && g.Estado == EstadoGiroCaja.VueltaPendiente)
            .Select(g => new { g.ValorEntregado, g.ValorLegalizado, g.ValorVueltasRecibidas }).ToListAsync(ct);
        var esperando = await OrdenesEsperandoGiro(caja).Select(i => i.Valor ?? 0).ToListAsync(ct);
        return new CajaResumenDto(caja.Id, caja.Empresa, caja.Nombre, caja.Tope, caja.SaldoMinimoAlerta, caja.SaldoActual,
            abiertos?.N ?? 0, abiertos?.V ?? 0,
            conVuelta.Count, conVuelta.Sum(g => Math.Max(0, g.ValorEntregado - (g.ValorLegalizado ?? 0) - g.ValorVueltasRecibidas)),
            Math.Max(0, caja.Tope - caja.SaldoActual),
            caja.SaldoMinimoAlerta > 0 && caja.SaldoActual < caja.SaldoMinimoAlerta,
            admin, girador, caja.FechaActualizacion, caja.ActualizadoPorUsuario?.Nombre,
            caja.ExigirGiroDesde, esperando.Count, esperando.Sum(), caja.HorasCorreccionGirador);
    }

    private IQueryable<MovimientoCajaDto> ProyectarMovimientos(IQueryable<MovimientoCaja> consulta) =>
        consulta.Select(m => new MovimientoCajaDto(m.Id, m.Tipo, m.Valor, m.SaldoDespues, m.Fecha, m.Usuario.Nombre, m.Nota,
            m.GiroCajaId, m.GiroCaja != null ? m.GiroCaja.Numero : null,
            m.GiroCaja != null ? m.GiroCaja.BeneficiarioCaja.Nombre : null,
            m.GiroCaja != null ? m.GiroCaja.ConceptoCaja.Nombre : null,
            m.Anulado, m.MotivoAnulacion, m.AnuladoPorUsuario != null ? m.AnuladoPorUsuario.Nombre : null, m.FechaAnulacion));

    private async Task<MovimientoCajaDto> MovimientoDtoAsync(int movimientoId, CancellationToken ct) =>
        await ProyectarMovimientos(db.MovimientosCaja.AsNoTracking().Where(m => m.Id == movimientoId)).FirstAsync(ct);

    private async Task<GiroCajaDto> GiroDtoAsync(int cajaId, int giroId, CancellationToken ct, int? usuarioId = null)
    {
        var g = await db.GirosCaja.AsNoTracking()
            .Include(x => x.Caja).Include(x => x.BeneficiarioCaja).Include(x => x.ConceptoCaja)
            .Include(x => x.GiradoPorUsuario).Include(x => x.LegalizadoPorUsuario).Include(x => x.AnuladoPorUsuario)
            .Include(x => x.OrdenesCompra).ThenInclude(o => o.InstanciaDocumento).ThenInclude(i => i.PasoActual)
            .Include(x => x.OrdenesCompra).ThenInclude(o => o.LiberadaPorUsuario)
            .FirstOrDefaultAsync(x => x.Id == giroId && x.CajaId == cajaId, ct)
            ?? throw new KeyNotFoundException("No se encontró el giro.");
        // OC liberadas: en qué giro se pagaron después (si ya).
        var idsLiberadas = g.OrdenesCompra.Where(o => o.Liberada).Select(o => o.InstanciaDocumentoId).ToList();
        var pagadasDespues = idsLiberadas.Count == 0 ? [] : await ReglaGiroCaja.PagosVigentes(db).AsNoTracking()
            .Where(o => idsLiberadas.Contains(o.InstanciaDocumentoId) && o.GiroCajaId != giroId)
            .Select(o => new { o.InstanciaDocumentoId, o.GiroCaja.Numero }).ToListAsync(ct);
        // El administrador puede marcar "no se usó" en un giro cerrado, si la OC sigue sin aprobar.
        var esAdmin = usuarioId is int uAdmin && (await PermisosAsync(uAdmin, ct)).Para(g.Caja.Empresa).Admin;
        var enPaso = new HashSet<int>();
        if (esAdmin && g.Estado == EstadoGiroCaja.Cerrado)
            foreach (var o in g.OrdenesCompra.Where(o => !o.Liberada))
                if (await EnPasoDeGiroAsync(g.Caja.Empresa, o.InstanciaDocumento, ct)) enPaso.Add(o.InstanciaDocumentoId);
        var otrosGastos = await db.GastosAdicionalesGirosCaja.AsNoTracking().Where(x => x.GiroCajaId == giroId).OrderBy(x => x.Id)
            .Select(x => new OtroGastoGiroResumenDto(x.ConceptoCajaId, x.ConceptoCaja.Nombre, x.Valor)).ToListAsync(ct);
        var movimientos = await ProyectarMovimientos(db.MovimientosCaja.AsNoTracking().Where(m => m.GiroCajaId == giroId).OrderBy(m => m.Fecha).ThenBy(m => m.Id))
            .ToListAsync(ct);
        var adjuntos = await db.AdjuntosGirosCaja.AsNoTracking().Where(a => a.GiroCajaId == giroId).OrderBy(a => a.Id)
            .Select(a => new AdjuntoGiroCajaDto(a.Id, a.Etapa, a.NombreArchivo, a.ContentType, a.TamanoBytes, a.Fecha, a.SubidoPorUsuario.Nombre))
            .ToListAsync(ct);
        return new GiroCajaDto(g.Id, g.CajaId, g.Caja.Empresa, g.Numero, g.Estado, g.Fecha, MapearBeneficiario(g.BeneficiarioCaja),
            new ConceptoCajaDto(g.ConceptoCaja.Id, g.ConceptoCaja.Nombre, g.ConceptoCaja.Activo, g.ConceptoCaja.EsPagoOrdenCompra),
            g.ValorEntregado, g.Nota, g.GiradoPorUsuario.Nombre, g.ValorLegalizado, g.FechaLegalizacion, g.LegalizadoPorUsuario?.Nombre,
            g.NotaLegalizacion, g.ValorVueltasRecibidas, g.VueltaPendiente, adjuntos.Count > 0, adjuntos.FirstOrDefault()?.NombreArchivo,
            g.FechaAnulacion, g.AnuladoPorUsuario?.Nombre, g.MotivoAnulacion,
            g.OrdenesCompra.Select(o => new OrdenCompraGiroDto(o.InstanciaDocumentoId, o.InstanciaDocumento.NumeroReferencia,
                o.InstanciaDocumento.Proveedor, o.Valor, o.InstanciaDocumento.PasoActual?.Nombre, o.ValorPagado ?? o.Valor,
                o.Liberada, o.FechaLiberacion, o.LiberadaPorUsuario?.Nombre, o.MotivoLiberacion,
                pagadasDespues.FirstOrDefault(p => p.InstanciaDocumentoId == o.InstanciaDocumentoId)?.Numero,
                enPaso.Contains(o.InstanciaDocumentoId))).ToList(),
            movimientos, adjuntos, usuarioId is int u && g.Estado != EstadoGiroCaja.Anulado && await PuedeAnularAsync(g, u, ct), otrosGastos);
    }

    private async Task<bool> PuedeAnularAsync(GiroCaja giro, int usuarioId, CancellationToken ct)
    {
        var (admin, girador) = (await PermisosAsync(usuarioId, ct)).Para(giro.Caja.Empresa);
        return admin || (girador && giro.GiradoPorUsuarioId == usuarioId && DentroDelPlazo(giro.Caja, giro));
    }

    private static BeneficiarioCajaDto MapearBeneficiario(BeneficiarioCaja b) =>
        new(b.Id, b.Nombre, b.Cedula, b.Telefono, b.Correo, b.EsInterno, b.Activo);

    private static double HorasPendiente(GiroCaja g, DateTime ahora) => g.Estado switch
    {
        EstadoGiroCaja.Abierto => (ahora - g.Fecha).TotalHours,
        EstadoGiroCaja.VueltaPendiente => (ahora - (g.FechaLegalizacion ?? g.Fecha)).TotalHours,
        _ => 0
    };

    /// <summary>Al peso (las OC de WO traen centavos).</summary>
    public static decimal Pesos(decimal valor) => Math.Round(valor, 0, MidpointRounding.AwayFromZero);

    private static decimal ValidarValor(decimal valor, string etiqueta, bool permitirCero = false)
    {
        if (valor < 0 || (valor == 0 && !permitirCero))
            throw new InvalidOperationException(permitirCero ? $"{etiqueta} no puede ser negativo." : $"{etiqueta} debe ser mayor que cero.");
        if (valor > ValorMaximoMovimiento) throw new InvalidOperationException($"{etiqueta} es demasiado alto.");
        if (valor != Math.Round(valor, 0)) throw new InvalidOperationException($"{etiqueta} va en pesos, sin centavos.");
        return valor;
    }

    private static string NormalizarNombre(string? texto, string etiqueta, int largo)
    {
        var limpio = string.Join(' ', (texto ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (limpio.Length == 0) throw new InvalidOperationException($"{etiqueta} es obligatorio.");
        if (limpio.Length > largo) throw new InvalidOperationException($"{etiqueta} no puede pasar de {largo} caracteres.");
        return limpio;
    }

    private static string[] Palabras(string? texto) =>
        (texto ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>"#12" o "12" → 12, para encontrar el giro por su número; -1 si la palabra no es un número.</summary>
    private static int NumeroDeGiro(string palabra) =>
        int.TryParse(palabra.TrimStart('#'), out var n) ? n : -1;

    private static string? Nota(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : Recortar(texto.Trim(), 500);

    private static string Motivo(AnularDto dto) =>
        Nota(dto.Motivo) ?? throw new InvalidOperationException("Escribe el motivo de la anulación.");

    private static string Recortar(string texto, int largo) => texto.Length <= largo ? texto : texto[..largo];

    private static string H(string? texto) => WebUtility.HtmlEncode(texto ?? "");

    /// <summary>
    /// Teléfono como "+57 3229444753" (2026-12-01): indicativo del país + número, solo dígitos. Sin "+" se
    /// asume Colombia (+57); "57..." con 12 dígitos también se entiende como +57.
    /// </summary>
    public static string? NormalizarTelefono(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var limpio = texto.Trim();
        string indicativo, numero;
        if (limpio.StartsWith('+'))
        {
            var partes = limpio[1..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (partes.Length < 2)
                throw new InvalidOperationException("Escribe el teléfono con su indicativo, ej. +57 3001234567.");
            indicativo = partes[0];
            numero = new string(partes[1].Where(c => c != ' ' && c != '-').ToArray());
        }
        else
        {
            var digitos = new string(limpio.Where(c => c != ' ' && c != '-').ToArray());
            (indicativo, numero) = digitos.Length == 12 && digitos.StartsWith("57") ? ("57", digitos[2..]) : ("57", digitos);
        }
        if (!SoloDigitos().IsMatch(indicativo) || indicativo.Length > 3)
            throw new InvalidOperationException("El indicativo del país tiene que ser de 1 a 3 números (Colombia = +57).");
        if (!SoloDigitos().IsMatch(numero) || numero.Length is < 7 or > 12)
            throw new InvalidOperationException("El teléfono tiene que tener solo números (entre 7 y 12 dígitos), sin letras ni signos.");
        return $"+{indicativo} {numero}";
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex CorreoValido();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex SoloDigitos();
}
