namespace MiPOS.Modelos
{
    public class CorteCaja
    {
        public int Id { get; set; }
        public int UsuarioId { get; set; }
        public string FechaApertura { get; set; } = string.Empty;
        public decimal MontoInicial { get; set; }
        public string? FechaCierre { get; set; }
        public decimal? EfectivoContado { get; set; }
        public decimal? TarjetaContado { get; set; }
        public decimal? TransferenciaContado { get; set; }
        public decimal? TotalEsperadoEfectivo { get; set; }
        public decimal? DiferenciaEfectivo { get; set; }
        public string Estado { get; set; } = "Abierto";
    }
}