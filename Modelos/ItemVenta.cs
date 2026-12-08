namespace MiPOS.Modelos
{
    public class ItemVenta
    {
        public int ProductoId { get; set; }
        public string CodigoBarras { get; set; } = string.Empty;
        public string Nombre { get; set; } = string.Empty;
        public bool EsGranel { get; set; }
        public string UnidadMedida { get; set; } = "PZA";
        public decimal Cantidad { get; set; }
        public decimal PrecioUnitario { get; set; }
        public decimal CostoUnitario { get; set; }
        public decimal Subtotal => Cantidad * PrecioUnitario;
    }
}