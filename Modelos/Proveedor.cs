namespace MiPOS.Modelos
{
    public class Proveedor
    {
        public int Id { get; set; }

         public string Empresa { get; set; } = string.Empty;
        public string Nombre { get; set; } = string.Empty;
        public string? Telefono { get; set; }
        public decimal SaldoPendiente { get; set; }
        public bool Activo { get; set; } = true;
    }
}