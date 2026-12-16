namespace Web.Services;

/// <summary>16/12/2026: pregunta antes de cargar dos veces el mismo cobro o el mismo cliente.
/// La ventana es Shared/AvisoRepetidoHost.razor (está en los layouts); acá solo se pide y se espera.</summary>
public class AvisoRepetidoService
{
    public class CobroParecido
    {
        public int CobranzaId { get; set; }
        public string Numero { get; set; } = "";
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Cliente { get; set; } = "";
        public string? CargadoPor { get; set; }
        public string? Medio { get; set; }
        public bool OtraFicha { get; set; }
    }
    public class FichaConPlata { public int ClienteId { get; set; } public string Nombre { get; set; } = ""; public decimal AFavor { get; set; } }
    public class AvisoCobro { public List<CobroParecido> Cobros { get; set; } = new(); public List<FichaConPlata> Fichas { get; set; } = new(); }
    public class FichaParecida
    {
        public int Id { get; set; }
        public string Nombre { get; set; } = "";
        public string? RazonSocial { get; set; }
        public string? Telefono { get; set; }
        public string? Cuit { get; set; }
        public string? Domicilio { get; set; }
        public string Motivo { get; set; } = "";
    }

    public class Pedido
    {
        public AvisoCobro? Cobro { get; init; }
        public List<FichaParecida>? Clientes { get; init; }
        /// <summary>null = volver sin guardar · 0 = guardar igual · otro = usar esa ficha.</summary>
        public TaskCompletionSource<int?> Respuesta { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public event Action<Pedido>? OnPedir;

    /// <summary>true = guardar igual. Si la pantalla no tiene la ventana montada no se traba: sigue.</summary>
    public async Task<bool> ConfirmarCobroAsync(AvisoCobro aviso) => await PedirAsync(new Pedido { Cobro = aviso }) is not null;

    public Task<int?> ElegirClienteAsync(List<FichaParecida> fichas) => PedirAsync(new Pedido { Clientes = fichas });

    private Task<int?> PedirAsync(Pedido p)
    {
        if (OnPedir is null) return Task.FromResult<int?>(0);
        OnPedir.Invoke(p);
        return p.Respuesta.Task;
    }
}

/// <summary>La persona eligió "Volver": no se guardó nada. El mensaje es para mostrar tal cual.</summary>
public class AvisoCanceladoException : Exception
{
    public AvisoCanceladoException(string mensaje) : base(mensaje) { }
}
