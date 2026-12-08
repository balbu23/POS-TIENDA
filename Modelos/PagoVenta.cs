namespace MiPOS.Modelos
{
    public class PagoVenta
    {
        public string MetodoPago { get; set; } = "Efectivo"; // Efectivo, Tarjeta, Transferencia, Credito
        public decimal Monto { get; set; }
        public string? Referencia { get; set; }
    }
}