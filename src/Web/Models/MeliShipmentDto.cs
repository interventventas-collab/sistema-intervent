namespace Web.Models;

public class MeliShipmentDto
{
    public int Id { get; set; }
    public long MeliShipmentId { get; set; }
    public long? MeliOrderId { get; set; }
    public string? Cuenta { get; set; }
    public string? Status { get; set; }
    public string? Substatus { get; set; }
    public string InternalStatus { get; set; } = "pending";
    // "me1" para envios manuales del vendedor (entrega propia), distinto a Flex.
    // Permite mostrar un badge "ME1" vs "FLEX" en la lista de Mapeo.
    public string? Mode { get; set; }
    public string? LogisticType { get; set; }
    public string? TrackingNumber { get; set; }
    public string? ReceiverName { get; set; }
    public string? ReceiverPhone { get; set; }
    public string? BuyerNickname { get; set; }
    public string? AddressLine { get; set; }
    public string? Neighborhood { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? ZipCode { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public string? GeolocationType { get; set; }
    public string? Comment { get; set; }
    /// <summary>2026-09-02: domicilio COMERCIAL (lo que la etiqueta del Flex imprime así).</summary>
    public bool EsComercial { get; set; }
    public string? ItemsSummary { get; set; }
    public decimal? OrderTotal { get; set; }
    public DateTime? DateCreated { get; set; }
    public DateTime? DateReadyToShip { get; set; }
    public DateTime? DateShipped { get; set; }
    public DateTime? DateDelivered { get; set; }
    public DateTime? EstimatedDeliveryFinal { get; set; }
    public DateTime? EstimatedDeliveryLimit { get; set; }
    public string? Notes { get; set; }
}

// 2026-07-17: respuesta del boton "Traer telefono ahora" (Flex).
public class TraerTelefonoResultDto
{
    public bool Ok { get; set; }
    public string? Phone { get; set; }
    public bool NotePosted { get; set; }
    public string? Message { get; set; }
}

public class MeliShipmentSyncResultDto
{
    public int TotalSynced { get; set; }
    public int TotalFlex { get; set; }
    public int TotalErrors { get; set; }
    public List<string> Errores { get; set; } = new();
}

public class PublicBaseUrlDto
{
    public string? Url { get; set; }
}

// Respuesta genérica de un conteo (ej: "X entregados hoy").
public class CountResultDto
{
    public int Count { get; set; }
}

public class StartPointDto
{
    public string? Address { get; set; }
    public decimal? Lat { get; set; }
    public decimal? Lng { get; set; }
    public string? Time { get; set; }
}

public class GeocodeResultDto
{
    public string DisplayName { get; set; } = "";
    public decimal Lat { get; set; }
    public decimal Lng { get; set; }
}

public class MeliMe1ShipmentDto
{
    public int Id { get; set; }
    public long MeliShipmentId { get; set; }
    public long? MeliOrderId { get; set; }
    public string? Cuenta { get; set; }
    public string? Status { get; set; }
    public string? Substatus { get; set; }
    public string? Mode { get; set; }
    public string? TrackingNumber { get; set; }
    public string? ReceiverName { get; set; }
    public string? ReceiverPhone { get; set; }
    public string? BuyerNickname { get; set; }
    public string? AddressLine { get; set; }
    public string? Neighborhood { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? ZipCode { get; set; }
    public string? Comment { get; set; }
    public string? ItemsSummary { get; set; }
    public decimal? OrderTotal { get; set; }
    public DateTime? DateCreated { get; set; }
    public DateTime? DateShipped { get; set; }
    public DateTime? DateDelivered { get; set; }
    public DateTime? EstimatedDeliveryFinal { get; set; }
    public DateTime? EstimatedDeliveryLimit { get; set; }
    public DateTime? LastSyncedAt { get; set; }
    // 2026-06-17: asignacion + registro de entrega por repartidor del sistema "Mis Pedidos".
    public int? RepartidorAsignadoId { get; set; }
    public string? RepartidorAsignadoNombre { get; set; }
    public int? EntregadoPorRepartidorId { get; set; }
    public string? EntregadoPorRepartidorNombre { get; set; }
    public string? RecibioNombre { get; set; }
    public string? RecibioDni { get; set; }
    public DateTime? EntregadoPorRepartidorAt { get; set; }
}

public class MeliMe1SyncResultDto
{
    public int TotalSynced { get; set; }
    public int TotalMe1 { get; set; }
    public int TotalErrors { get; set; }
    public List<string> Errores { get; set; } = new();
}
