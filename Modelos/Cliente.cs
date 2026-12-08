namespace MiPOS.Modelos
{
    public class Cliente
    {
        public int Id { get; set; }
        public string Nombre { get; set; } = string.Empty;
        public string? Telefono { get; set; }
        public decimal LimiteCredito { get; set; }
        public decimal SaldoActual { get; set; }
        public decimal CreditoDisponible => LimiteCredito - SaldoActual;
        public bool Activo { get; set; } = true;
    }
}