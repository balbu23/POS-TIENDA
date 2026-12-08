using System;

namespace MiPOS.Modelos
{
    public class Producto
    {
        public int Id { get; set; }
        public string CodigoBarras { get; set; } = string.Empty;
        public string Nombre { get; set; } = string.Empty;
        public bool EsGranel { get; set; }
        public string UnidadMedida { get; set; } = "PZA"; // PZA, KG, LT, etc.
        public decimal PrecioVenta { get; set; }
        public decimal CostoPromedio { get; set; }
        public decimal StockActual { get; set; }
        public decimal StockMinimo { get; set; }
        public bool ControlaCaducidad { get; set; }
        public bool Activo { get; set; } = true;
        public string FechaCreacion { get; set; } = string.Empty;
    }
}