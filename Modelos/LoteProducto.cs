using System;

namespace MiPOS.Modelos
{
    public class LoteProducto
    {
        public int Id { get; set; }
        public int ProductoId { get; set; }
        public string CodigoLote { get; set; } = string.Empty;
        public DateTime FechaCaducidad { get; set; }
        public decimal CantidadDisponible { get; set; }
        public decimal CostoUnitario { get; set; }
        public string FechaIngreso { get; set; } = string.Empty;
    }
}