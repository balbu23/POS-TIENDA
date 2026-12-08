namespace MiPOS.Modelos
{
    public class EnvaseRetornable
    {
        public int Id { get; set; }
        public int ProductoId { get; set; }
        public string NombreProducto { get; set; } = string.Empty;
        public string DescripcionEnvase { get; set; } = string.Empty;
        public decimal PrecioEnvase { get; set; }
        public decimal StockEnvasesVacios { get; set; }
    }
}