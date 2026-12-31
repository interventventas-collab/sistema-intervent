namespace Web.Models;

// 2026-12-30: "Devolver a Colombraro" (Stock). Fechas en UTC → ToArTime().
public record DevolverResumenDto(int Unidades, int FaltaNotaCredito);
public record DevolverItemDto(int Id, int? ProductoId, int? ComboId, string Codigo, string Nombre, string? Variante,
    int Cantidad, int Descontado, bool ConProducto, int? StockAhora, bool StockInfinito, List<int> Cargas, DateTime Ultima);
public record DevolverAgregadoDto(int Cantidad, int Descontado, int Tenias);
public record DevolverDto(int Id, string Estado, DateTime? CreatedAt, DateTime? CerradaAt, string? CerradaPor,
    DateTime? NotaCreditoAt, int Unidades, int Codigos, List<DevolverItemDto> Items, DevolverAgregadoDto? Agregado = null);
public record DevolverFilaDto(int Id, DateTime? CerradaAt, int Unidades, int Codigos, DateTime? NotaCreditoAt);
public record DevolverVarianteDto(int? ProductoId, int? ComboId, string Sku, string Nombre, string Color, int Stock, bool Infinito, bool Armado);
public record DevolverGrupoDto(string Codigo, string Nombre, List<DevolverVarianteDto> Variantes);
public record DevolverArchivoDto(string Nombre, string Base64);
