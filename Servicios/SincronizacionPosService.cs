using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MiPOS.Datos;
using MiPOS.Modelos;

namespace MiPOS.Servicios
{
    public static class SincronizacionPosService
    {
        private static readonly string RutaEstado = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "estado_operativo_pos.json");

        private static readonly string RutaBitacoraCuentas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "bitacora_cuentas_envases.json");

        public static event Action? InventarioActualizado;
        public static event Action? ProveedoresActualizados;
        public static event Action? PromocionesActualizadas;
        public static event Action? VentasTurnoActualizadas;
        public static event Action? ReportesActualizados;
        public static event Action<int>? TurnoCerrado;

        private static EstadoOperativoData _estado = CargarEstado();

        public static void NotificarInventarioActualizado() => InventarioActualizado?.Invoke();

        public static void NotificarVentasTurnoActualizadas() => VentasTurnoActualizadas?.Invoke();

        // =========================================================================
        // 1. PRODUCTOS ACTIVOS / BAJAS (SOFT-DELETE EN SQLITE) Y EXPORTACIÓN CSV/EXCEL
        // =========================================================================
        public static void CambiarEstadoProducto(int productoId, bool activo)
        {
            var repoProd = new RepositorioProductos();
            repoProd.CambiarEstadoActivo(productoId, activo);

            if (activo) _estado.ProductosDadosDeBajaIds.Remove(productoId);
            else _estado.ProductosDadosDeBajaIds.Add(productoId);

            GuardarEstado();
            InventarioActualizado?.Invoke();
            PromocionesActualizadas?.Invoke();
        }

        public static string ExportarInventarioCsv(IEnumerable<Producto> productos, string rutaDestino)
        {
            var sb = new StringBuilder();
            sb.AppendLine("ID,CodigoBarras,Nombre,UnidadMedida,EsGranel,CostoPromedio,PrecioVenta,StockActual,StockMinimo,Estatus");

            foreach (var p in productos)
            {
                string estatus = p.Activo ? "Activo" : "Dado de baja";
                string codigo = EscaparCsv(p.CodigoBarras);
                string nombre = EscaparCsv(p.Nombre);
                string unidad = EscaparCsv(p.UnidadMedida);
                string granel = p.EsGranel ? "Si" : "No";

                sb.AppendLine($"{p.Id},{codigo},{nombre},{unidad},{granel},{p.CostoPromedio:0.00},{p.PrecioVenta:0.00},{p.StockActual:0.##},{p.StockMinimo:0.##},{estatus}");
            }

            File.WriteAllText(rutaDestino, sb.ToString(), new UTF8Encoding(true));
            return rutaDestino;
        }

        // =========================================================================
        // 2. RECEPCIÓN <-> CATÁLOGO <-> PROVEEDORES (COMPRAS Y CANCELACIONES)
        // =========================================================================
        public static List<Proveedor> ObtenerProveedoresActivos()
        {
            var repo = new RepositorioCuentasYEnvases();
            var todos = repo.ObtenerProveedores() ?? new List<Proveedor>();
            var bajas = ObtenerIdsProveedoresDadosDeBaja();
            return todos.Where(p => !bajas.Contains(p.Id)).ToList();
        }

        public static (bool Exitoso, string Mensaje) RegistrarTicketCompra(
            int proveedorId,
            string proveedorNombre,
            string folioTicket,
            List<ItemCompraRecepcion> partidas,
            int usuarioId)
        {
            if (string.IsNullOrWhiteSpace(folioTicket))
                return (false, "Debes indicar el folio del ticket de compra.");
            if (_estado.TicketsCompra.Any(t =>
                t.ProveedorId == proveedorId &&
                t.Folio.Equals(folioTicket.Trim(), StringComparison.OrdinalIgnoreCase)))
                return (false, $"El folio '{folioTicket}' ya está registrado para este proveedor.");

            var repoMov = new RepositorioMovimientosInventario();
            var resultadoCompra = repoMov.RegistrarCompraProveedor(
                proveedorId,
                proveedorNombre,
                folioTicket,
                partidas,
                usuarioId);
            if (!resultadoCompra.Exitoso)
                return (false, resultadoCompra.Mensaje);

            _estado.TicketsCompra.Add(new TicketCompraRegistro
            {
                Folio = folioTicket.Trim(),
                ProveedorId = proveedorId,
                ProveedorNombre = proveedorNombre,
                Fecha = DateTime.Now,
                Total = resultadoCompra.Total,
                Cancelado = false,
                Partidas = partidas.ToList()
            });
            bool estadoGuardado = GuardarEstado(out string? errorEstado);
            bool bitacoraGuardada = RegistrarDeudaCompraEnBitacoraProveedor(
                proveedorId,
                folioTicket.Trim(),
                resultadoCompra.Total,
                $"Compra recepción ({partidas.Count} partidas)",
                out string? errorBitacora);

            InventarioActualizado?.Invoke();
            ProveedoresActualizados?.Invoke();
            ReportesActualizados?.Invoke();

            var erroresPersistencia = new List<string>();
            if (!estadoGuardado)
                erroresPersistencia.Add($"historial local: {errorEstado}");
            if (!bitacoraGuardada)
                erroresPersistencia.Add($"bitácora de cuentas: {errorBitacora}");
            if (erroresPersistencia.Count > 0)
                return (true, $"La compra quedó registrada en la base de datos, pero falló la persistencia de {string.Join("; ", erroresPersistencia)}.");

            return (true, $"Compra '{folioTicket}' registrada. Inventario actualizado y saldo cargado a {proveedorNombre}.");
        }

        public static bool CancelarTicketCompra(string folioTicket, string motivoCancelacion, out string mensaje)
        {
            var ticket = _estado.TicketsCompra.FirstOrDefault(t =>
                t.Folio.Equals(folioTicket.Trim(), StringComparison.OrdinalIgnoreCase));

            if (ticket == null)
            {
                mensaje = $"No se encontró el ticket de compra '{folioTicket}'.";
                return false;
            }
            if (ticket.Cancelado)
            {
                mensaje = $"El ticket '{folioTicket}' ya se encuentra cancelado.";
                return false;
            }

            var repoMov = new RepositorioMovimientosInventario();
            var resultadoReversion = repoMov.RevertirStockPorCancelacionCompra(
                ticket.Partidas.Select(p => (p.ProductoId, p.Cantidad)).ToList(),
                ticket.ProveedorId,
                ticket.Folio,
                ticket.Total);
            if (!resultadoReversion.Exitoso)
            {
                mensaje = resultadoReversion.Mensaje;
                return false;
            }

            foreach (var p in ticket.Partidas)
            {
                _estado.ArticulosCompraCancelados.Add(new ArticuloCanceladoCompraRegistro
                {
                    FolioTicket = ticket.Folio,
                    ProveedorNombre = ticket.ProveedorNombre,
                    ProductoId = p.ProductoId,
                    Codigo = p.Codigo,
                    NombreProducto = p.NombreProducto,
                    CantidadRevertida = p.Cantidad,
                    CostoUnitario = p.PrecioCompra,
                    Motivo = string.IsNullOrWhiteSpace(motivoCancelacion) ? "Ticket de compra cancelado" : motivoCancelacion.Trim(),
                    FechaCancelacion = DateTime.Now
                });
            }

            ticket.Cancelado = true;
            bool estadoGuardado = GuardarEstado(out string? errorEstado);

            bool bitacoraCancelada = CancelarDeudaCompraEnBitacoraProveedor(
                ticket.ProveedorId,
                ticket.Folio,
                out string? errorBitacora);

            InventarioActualizado?.Invoke();
            ProveedoresActualizados?.Invoke();
            ReportesActualizados?.Invoke();

            if (!estadoGuardado || !bitacoraCancelada)
            {
                var errores = new List<string>();
                if (!estadoGuardado)
                    errores.Add($"historial local: {errorEstado}");
                if (!bitacoraCancelada)
                    errores.Add($"bitácora de cuentas: {errorBitacora}");
                mensaje = $"El inventario y saldo se revirtieron en la base de datos, pero falló la persistencia de {string.Join("; ", errores)}.";
                return true;
            }

            mensaje = $"Ticket '{folioTicket}' cancelado. Stock revertido y artículos enviados a Catálogo -> Cancelados.";
            return true;
        }

        public static List<TicketCompraRegistro> ObtenerTicketsCompraActivos() =>
            _estado.TicketsCompra.Where(t => !t.Cancelado).OrderByDescending(t => t.Fecha).ToList();

        public static List<ArticuloCanceladoCompraRegistro> ObtenerArticulosCompraCancelados() =>
            _estado.ArticulosCompraCancelados.OrderByDescending(x => x.FechaCancelacion).ToList();

        // =========================================================================
        // 3. MERMAS <-> CATÁLOGO ("CONGELADO POR MERMA")
        // =========================================================================
        public static (bool Exitoso, string Mensaje) RegistrarMermaProducto(
            Producto producto,
            decimal cantidad,
            string motivo,
            int usuarioId,
            int? supervisorId = null,
            int? loteId = null,
            bool requiereReposicionProveedor = false)
        {
            var repoMov = new RepositorioMovimientosInventario();
            var res = repoMov.RegistrarMerma(
                productoId: producto.Id,
                cantidad: cantidad,
                motivo: motivo,
                usuarioId: usuarioId,
                supervisorId: supervisorId,
                loteId: loteId,
                requiereReposicionProveedor: requiereReposicionProveedor);

            if (!res.Exitoso)
                return (false, res.Mensaje);

            decimal importe = cantidad * producto.CostoPromedio;
            _estado.MermasCongeladas.Add(new ProductoCongeladoMermaRegistro
            {
                Id = _estado.SiguienteIdMerma++,
                FolioMerma = res.Folio ?? $"MRM-{_estado.SiguienteIdMerma:D4}",
                ProductoId = producto.Id,
                Codigo = producto.CodigoBarras,
                NombreProducto = producto.Nombre,
                Cantidad = cantidad,
                CostoUnitario = producto.CostoPromedio,
                ImporteTotal = importe,
                Estado = "Congelado por Merma",
                Motivo = string.IsNullOrWhiteSpace(motivo) ? "Merma operativa" : motivo.Trim(),
                Fecha = DateTime.Now
            });

            _estado.MovimientosTurnoActual.Add(new MovimientoFinancieroTurno
            {
                Fecha = DateTime.Now,
                Categoria = "Merma",
                Folio = res.Folio ?? $"MRM-{_estado.SiguienteIdMerma - 1:D4}",
                Concepto = $"{cantidad:0.##}x {producto.Nombre} ({motivo})",
                MetodoPago = "Merma",
                Monto = importe,
                EsIngreso = false
            });

            GuardarEstado();
            InventarioActualizado?.Invoke();
            ReportesActualizados?.Invoke();

            return (true, res.Mensaje);
        }

        public static List<ProductoCongeladoMermaRegistro> ObtenerProductosCongeladosMerma() =>
            _estado.MermasCongeladas.OrderByDescending(m => m.Fecha).ToList();

        // =========================================================================
        // 4. PROMOCIONES (HERRAMIENTAS <-> MAINWINDOW)
        // =========================================================================
        public static void GuardarPromocion(PromocionActivaRegistro promo)
        {
            _estado.Promociones.RemoveAll(p => p.ProductoId == promo.ProductoId);
            if (promo.Activa)
                _estado.Promociones.Add(promo);

            GuardarEstado();
            PromocionesActualizadas?.Invoke();
        }

        public static void EliminarPromocion(int productoId)
        {
            _estado.Promociones.RemoveAll(p => p.ProductoId == productoId);
            GuardarEstado();
            PromocionesActualizadas?.Invoke();
        }

        public static PromocionActivaRegistro? ObtenerPromocionActiva(int productoId, string? codigoBarras = null)
        {
            return _estado.Promociones.FirstOrDefault(p =>
                p.Activa &&
                (p.ProductoId == productoId ||
                 (!string.IsNullOrWhiteSpace(codigoBarras) &&
                  p.CodigoProducto.Equals(codigoBarras.Trim(), StringComparison.OrdinalIgnoreCase))));
        }

        public static List<PromocionActivaRegistro> ObtenerTodasPromociones() =>
            _estado.Promociones.ToList();

        // =========================================================================
        // 5. VENTAS DEL TURNO, REPORTES Y CIERRE / CORTE DE CAJA (F8)
        // =========================================================================
        public static int ObtenerNumeroTurnoActual() => _estado.TurnoActualNumero;

        public static void RegistrarVentaEnTurno(
            string folioTicket,
            string clienteNombre,
            decimal total,
            string metodoPago,
            int cantidadArticulos)
        {
            var now = DateTime.Now;
            _estado.TicketsTurnoActual.Add(new TicketTurnoResumen
            {
                Folio = folioTicket,
                Hora = now.ToString("HH:mm:ss"),
                Fecha = now,
                Cliente = string.IsNullOrWhiteSpace(clienteNombre) ? "Público general" : clienteNombre,
                MetodoPago = metodoPago,
                Articulos = cantidadArticulos,
                Total = total
            });

            _estado.MovimientosTurnoActual.Add(new MovimientoFinancieroTurno
            {
                Fecha = now,
                Categoria = "Venta",
                Folio = folioTicket,
                Concepto = $"Ticket {folioTicket} ({clienteNombre})",
                MetodoPago = metodoPago,
                Monto = total,
                EsIngreso = true
            });

            GuardarEstado();
            VentasTurnoActualizadas?.Invoke();
            ReportesActualizados?.Invoke();
        }

        public static void RegistrarPagoProveedorReporte(
            string folioPago,
            string proveedorNombre,
            string folioTicketCompra,
            decimal monto,
            string metodoPago,
            string nota)
        {
            var now = DateTime.Now;
            _estado.HistorialComprasProveedores.Add(new MovimientoReporteProveedor
            {
                Fecha = now,
                FolioPago = folioPago,
                Proveedor = proveedorNombre,
                TicketCompra = folioTicketCompra,
                MetodoPago = metodoPago,
                Monto = monto,
                Nota = nota
            });

            _estado.MovimientosTurnoActual.Add(new MovimientoFinancieroTurno
            {
                Fecha = now,
                Categoria = "PagoProveedor",
                Folio = folioPago,
                Concepto = $"Pago a {proveedorNombre} (Ticket {folioTicketCompra})",
                MetodoPago = metodoPago,
                Monto = monto,
                EsIngreso = false
            });

            GuardarEstado();
            ReportesActualizados?.Invoke();
        }

        public static void RegistrarFiadoLiquidadoReporte(
            string folioAbono,
            string clienteNombre,
            string folioTicketFiado,
            decimal monto,
            string metodoPago,
            bool ticketLiquidadoPorCompleto)
        {
            var now = DateTime.Now;
            if (ticketLiquidadoPorCompleto)
            {
                _estado.HistorialFiadosLiquidados.Add(new MovimientoReporteFiadoLiquidado
                {
                    Fecha = now,
                    FolioLiquidacion = folioAbono,
                    Cliente = clienteNombre,
                    TicketFiado = folioTicketFiado,
                    MetodoPago = metodoPago,
                    MontoLiquidado = monto
                });
            }

            _estado.MovimientosTurnoActual.Add(new MovimientoFinancieroTurno
            {
                Fecha = now,
                Categoria = "AbonoFiado",
                Folio = folioAbono,
                Concepto = $"{(ticketLiquidadoPorCompleto ? "Liquidación" : "Abono")} fiado: {clienteNombre} ({folioTicketFiado})",
                MetodoPago = metodoPago,
                Monto = monto,
                EsIngreso = true
            });

            GuardarEstado();
            ReportesActualizados?.Invoke();
        }

        public static List<TicketTurnoResumen> ObtenerTicketsTurnoActual(int? corteIdSqlite = null)
        {
            if (_estado.TicketsTurnoActual.Count > 0)
                return _estado.TicketsTurnoActual.OrderByDescending(t => t.Fecha).ToList();

            if (corteIdSqlite.HasValue && corteIdSqlite.Value > 0)
            {
                try
                {
                    var repoVentas = new RepositorioVentas();
                    return repoVentas.ObtenerVentasDelCorte(corteIdSqlite.Value);
                }
                catch { }
            }

            return new List<TicketTurnoResumen>();
        }

        public static List<MovimientoFinancieroTurno> ObtenerMovimientosTurnoActual() =>
            _estado.MovimientosTurnoActual.OrderByDescending(m => m.Fecha).ToList();

        public static List<MovimientoReporteProveedor> ObtenerReporteComprasProveedores() =>
            _estado.HistorialComprasProveedores.OrderByDescending(x => x.Fecha).ToList();

        public static List<MovimientoReporteFiadoLiquidado> ObtenerReporteFiadoLiquidado() =>
            _estado.HistorialFiadosLiquidados.OrderByDescending(x => x.Fecha).ToList();

        public static int CerrarTurnoYReiniciar(int turnoCerradoNumero, decimal fondoInicial, decimal efectivoContado)
        {
            int siguienteTurno = turnoCerradoNumero + 1;

            _estado.HistorialCortes.Add(new HistorialCorteTurnoRegistro
            {
                NumeroTurno = turnoCerradoNumero,
                FechaCierre = DateTime.Now,
                FondoInicial = fondoInicial,
                EfectivoContado = efectivoContado,
                TotalTickets = _estado.TicketsTurnoActual.Count,
                Movimientos = _estado.MovimientosTurnoActual.ToList()
            });

            _estado.TicketsTurnoActual.Clear();
            _estado.MovimientosTurnoActual.Clear();
            _estado.TurnoActualNumero = siguienteTurno;

            GuardarEstado();
            VentasTurnoActualizadas?.Invoke();
            ReportesActualizados?.Invoke();
            TurnoCerrado?.Invoke(siguienteTurno);

            return siguienteTurno;
        }

        // =========================================================================
        // HELPERS PRIVADOS
        // =========================================================================
        private static HashSet<int> ObtenerIdsProveedoresDadosDeBaja()
        {
            try
            {
                if (!File.Exists(RutaBitacoraCuentas)) return new HashSet<int>();
                using var doc = JsonDocument.Parse(File.ReadAllText(RutaBitacoraCuentas));
                if (doc.RootElement.TryGetProperty("ProveedoresDadosDeBajaIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    return arr.EnumerateArray().Select(x => x.GetInt32()).ToHashSet();
            }
            catch { }
            return new HashSet<int>();
        }

        private static bool RegistrarDeudaCompraEnBitacoraProveedor(
            int proveedorId,
            string folio,
            decimal total,
            string concepto,
            out string? error)
        {
            try
            {
                var nodo = File.Exists(RutaBitacoraCuentas)
                    ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(RutaBitacoraCuentas)) ?? new()
                    : new Dictionary<string, JsonElement>();

                var compras = nodo.TryGetValue("ComprasProveedores", out var elCompras)
                    ? JsonSerializer.Deserialize<List<Dictionary<string, object>>>(elCompras.GetRawText()) ?? new()
                    : new List<Dictionary<string, object>>();

                int nextId = nodo.TryGetValue("SiguienteIdCompraProv", out var elId) ? elId.GetInt32() : (compras.Count + 1);

                compras.Add(new Dictionary<string, object>
                {
                    ["Id"] = nextId,
                    ["ProveedorId"] = proveedorId,
                    ["FolioTicket"] = folio,
                    ["Fecha"] = DateTime.Now,
                    ["Concepto"] = concepto,
                    ["Total"] = total,
                    ["Abonado"] = 0m
                });

                nodo["SiguienteIdCompraProv"] = JsonSerializer.SerializeToElement(nextId + 1);
                nodo["ComprasProveedores"] = JsonSerializer.SerializeToElement(compras);

                Directory.CreateDirectory(Path.GetDirectoryName(RutaBitacoraCuentas)!);
                File.WriteAllText(RutaBitacoraCuentas, JsonSerializer.Serialize(nodo, new JsonSerializerOptions { WriteIndented = true }));
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool CancelarDeudaCompraEnBitacoraProveedor(int proveedorId, string folio, out string? error)
        {
            try
            {
                if (!File.Exists(RutaBitacoraCuentas))
                {
                    error = null;
                    return true;
                }
                var nodo = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(RutaBitacoraCuentas));
                if (nodo == null || !nodo.TryGetValue("ComprasProveedores", out var elCompras))
                {
                    error = null;
                    return true;
                }

                var compras = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(elCompras.GetRawText()) ?? new();
                compras.RemoveAll(c =>
                    c.TryGetValue("ProveedorId", out var pid) && pid.GetInt32() == proveedorId &&
                    c.TryGetValue("FolioTicket", out var f) && string.Equals(f.GetString(), folio, StringComparison.OrdinalIgnoreCase));

                nodo["ComprasProveedores"] = JsonSerializer.SerializeToElement(compras);
                File.WriteAllText(RutaBitacoraCuentas, JsonSerializer.Serialize(nodo, new JsonSerializerOptions { WriteIndented = true }));
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
        public static void RegistrarDevolucionOCambioEnTurno(
            string folioCambio,
            string folioTicketOriginal,
            decimal diferenciaNeta,
            string metodoPago,
            string resumenArticulos)
        {
            var now = DateTime.Now;
            if (diferenciaNeta != 0m)
            {
                _estado.MovimientosTurnoActual.Add(new MovimientoFinancieroTurno
                {
                    Fecha = now,
                    Categoria = diferenciaNeta > 0 ? "CambioCobro" : "DevolucionEfectivo",
                    Folio = folioCambio,
                    Concepto = $"{(diferenciaNeta > 0 ? "Diferencia cambio" : "Devolución")} ticket {folioTicketOriginal}: {resumenArticulos}",
                    MetodoPago = metodoPago,
                    Monto = Math.Abs(diferenciaNeta),
                    EsIngreso = diferenciaNeta > 0
                });
            }

            GuardarEstado();
            VentasTurnoActualizadas?.Invoke();
            ReportesActualizados?.Invoke();
        }

        private static string EscaparCsv(string val) =>
            $"\"{(val ?? string.Empty).Replace("\"", "\"\"")}\"";

        private static EstadoOperativoData CargarEstado()
        {
            try
            {
                if (File.Exists(RutaEstado))
                    return JsonSerializer.Deserialize<EstadoOperativoData>(File.ReadAllText(RutaEstado)) ?? new EstadoOperativoData();
            }
            catch { }
            return new EstadoOperativoData();
        }

        private static void GuardarEstado() => GuardarEstado(out _);

        private static bool GuardarEstado(out string? error)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RutaEstado)!);
                File.WriteAllText(RutaEstado, JsonSerializer.Serialize(_estado, new JsonSerializerOptions { WriteIndented = true }));
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    // =========================================================================
    // MODELOS DEL ESTADO OPERATIVO
    // =========================================================================
    public sealed class EstadoOperativoData
    {
        public int TurnoActualNumero { get; set; } = 1;
        public int SiguienteIdMerma { get; set; } = 1;
        public HashSet<int> ProductosDadosDeBajaIds { get; set; } = new();
        public List<TicketCompraRegistro> TicketsCompra { get; set; } = new();
        public List<ArticuloCanceladoCompraRegistro> ArticulosCompraCancelados { get; set; } = new();
        public List<ProductoCongeladoMermaRegistro> MermasCongeladas { get; set; } = new();
        public List<PromocionActivaRegistro> Promociones { get; set; } = new();
        public List<TicketTurnoResumen> TicketsTurnoActual { get; set; } = new();
        public List<MovimientoFinancieroTurno> MovimientosTurnoActual { get; set; } = new();
        public List<MovimientoReporteProveedor> HistorialComprasProveedores { get; set; } = new();
        public List<MovimientoReporteFiadoLiquidado> HistorialFiadosLiquidados { get; set; } = new();
        public List<HistorialCorteTurnoRegistro> HistorialCortes { get; set; } = new();
    }

    public sealed class ItemCompraRecepcion
    {
        public int ProductoId { get; set; }
        public string Codigo { get; set; } = string.Empty;
        public string NombreProducto { get; set; } = string.Empty;
        public decimal Cantidad { get; set; }
        public decimal PrecioCompra { get; set; }
        public string? CodigoLote { get; set; }
        public DateTime? FechaCaducidad { get; set; }
        public decimal Subtotal => Cantidad * PrecioCompra;
    }

    public sealed class TicketCompraRegistro
    {
        public string Folio { get; set; } = string.Empty;
        public int ProveedorId { get; set; }
        public string ProveedorNombre { get; set; } = string.Empty;
        public DateTime Fecha { get; set; }
        public decimal Total { get; set; }
        public bool Cancelado { get; set; }
        public List<ItemCompraRecepcion> Partidas { get; set; } = new();
    }

    public sealed class ArticuloCanceladoCompraRegistro
    {
        public string FolioTicket { get; set; } = string.Empty;
        public string ProveedorNombre { get; set; } = string.Empty;
        public int ProductoId { get; set; }
        public string Codigo { get; set; } = string.Empty;
        public string NombreProducto { get; set; } = string.Empty;
        public decimal CantidadRevertida { get; set; }
        public decimal CostoUnitario { get; set; }
        public string Motivo { get; set; } = string.Empty;
        public DateTime FechaCancelacion { get; set; }
        public string FechaTexto => FechaCancelacion.ToString("dd/MM/yyyy HH:mm");
    }

    public sealed class ProductoCongeladoMermaRegistro
    {
        public int Id { get; set; }
        public string FolioMerma { get; set; } = string.Empty;
        public int ProductoId { get; set; }
        public string Codigo { get; set; } = string.Empty;
        public string NombreProducto { get; set; } = string.Empty;
        public decimal Cantidad { get; set; }
        public decimal CostoUnitario { get; set; }
        public decimal ImporteTotal { get; set; }
        public string Estado { get; set; } = "Congelado por Merma";
        public string Motivo { get; set; } = string.Empty;
        public DateTime Fecha { get; set; }
        public string FechaTexto => Fecha.ToString("dd/MM/yyyy HH:mm");
    }

    public sealed class PromocionActivaRegistro
    {
        public int ProductoId { get; set; }
        public string CodigoProducto { get; set; } = string.Empty;
        public string NombreProducto { get; set; } = string.Empty;
        public string TituloPromocion { get; set; } = string.Empty;
        public string DescripcionDetalle { get; set; } = string.Empty;
        public decimal PrecioPromocion { get; set; }
        public bool Activa { get; set; } = true;
    }

    public sealed class TicketTurnoResumen
    {
        public string Folio { get; set; } = string.Empty;
        public string Hora { get; set; } = string.Empty;
        public DateTime Fecha { get; set; }
        public string Cliente { get; set; } = string.Empty;
        public string MetodoPago { get; set; } = string.Empty;
        public int Articulos { get; set; }
        public decimal Total { get; set; }
    }

    public sealed class MovimientoFinancieroTurno
    {
        public DateTime Fecha { get; set; }
        public string Categoria { get; set; } = string.Empty;
        public string Folio { get; set; } = string.Empty;
        public string Concepto { get; set; } = string.Empty;
        public string MetodoPago { get; set; } = string.Empty;
        public decimal Monto { get; set; }
        public bool EsIngreso { get; set; }
        public string HoraTexto => Fecha.ToString("HH:mm");
    }

    public sealed class MovimientoReporteProveedor
    {
        public DateTime Fecha { get; set; }
        public string FolioPago { get; set; } = string.Empty;
        public string Proveedor { get; set; } = string.Empty;
        public string TicketCompra { get; set; } = string.Empty;
        public string MetodoPago { get; set; } = string.Empty;
        public decimal Monto { get; set; }
        public string Nota { get; set; } = string.Empty;
        public string FechaTexto => Fecha.ToString("dd/MM/yyyy HH:mm");
    }

    public sealed class MovimientoReporteFiadoLiquidado
    {
        public DateTime Fecha { get; set; }
        public string FolioLiquidacion { get; set; } = string.Empty;
        public string Cliente { get; set; } = string.Empty;
        public string TicketFiado { get; set; } = string.Empty;
        public string MetodoPago { get; set; } = string.Empty;
        public decimal MontoLiquidado { get; set; }
        public string FechaTexto => Fecha.ToString("dd/MM/yyyy HH:mm");
    }

    public sealed class HistorialCorteTurnoRegistro
    {
        public int NumeroTurno { get; set; }
        public DateTime FechaCierre { get; set; }
        public decimal FondoInicial { get; set; }
        public decimal EfectivoContado { get; set; }
        public int TotalTickets { get; set; }
        public List<MovimientoFinancieroTurno> Movimientos { get; set; } = new();
    }
    
        
}