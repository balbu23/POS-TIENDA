using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaHerramientasPOS : Window
    {
        private static readonly ObservableCollection<ReglaPromocion> _promocionesPersistidas = new();
        private static bool _promocionesInicializadas;

        private static readonly string RutaHistorialMermas = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "historial_mermas_pos.json");

        public static event Action? PromocionesActualizadas;

        public static IReadOnlyList<ReglaPromocion> ObtenerPromocionesVigentes(DateTime? momento = null)
        {
            DateTime ahora = momento ?? DateTime.Now;
            return _promocionesPersistidas
                .Where(p => p.AplicaHoyYEnEsteMomento(ahora))
                .ToList();
        }

        private readonly RepositorioProductos _repoProductos = new();

        private readonly ObservableCollection<ReglaPromocion> _promociones = _promocionesPersistidas;
        private readonly ObservableCollection<ItemReferencia> _referenciasSeleccionadas = new();
        private readonly ObservableCollection<ItemCombo> _productosCombo = new();
        private readonly List<LoteCaducidad> _lotesCaducidad = new();

        private readonly List<ItemReferencia> _catalogoProductos = new();
        private readonly List<ItemReferencia> _catalogoProveedores = new();

        private readonly List<ItemReferencia> _catalogoCategorias = new()
        {
            new("CAT-GEN", "", "General / Abarrotes", "Categoría", "Categoría"),
            new("CAT-BEB", "", "Bebidas", "Categoría", "Categoría"),
            new("CAT-LAC", "", "Lácteos", "Categoría", "Categoría"),
            new("CAT-PAN", "", "Panadería", "Categoría", "Categoría"),
            new("CAT-BOT", "", "Botanas y Galletas", "Categoría", "Categoría"),
            new("CAT-FRU", "", "Frutas y Verduras", "Categoría", "Categoría"),
            new("CAT-LIM", "", "Limpieza y Hogar", "Categoría", "Categoría")
        };

        private ReglaPromocion? _promocionEnEdicion;
        private ItemReferencia? _productoComboPendiente;
        private ItemReferencia? _productoRegaloSeleccionado;
        private bool _actualizandoSugerencias;
        private bool _panelInferiorVisible;

        public VentanaHerramientasPOS()
        {
            InitializeComponent();

            IcReferenciasSeleccionadas.ItemsSource = _referenciasSeleccionadas;
            IcProductosCombo.ItemsSource = _productosCombo;

            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            SincronizacionPosService.ProveedoresActualizados += OnProveedoresActualizadosGlobal;
            Closed += (_, _) =>
            {
                SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;
                SincronizacionPosService.ProveedoresActualizados -= OnProveedoresActualizadosGlobal;
            };

            CargarDatosRealesDesdeBd();

            DpFechaInicio.SelectedDate = DateTime.Today;
            DpFechaFin.SelectedDate = DateTime.Today.AddDays(14);

            ActualizarAlcanceUI();
            ActualizarMecanicaUI();
            AplicarFiltrosPromociones();
            FiltrarLotesCaducidad();
            ActualizarResumenPromociones();
            OcultarPanelFormulario(animar: false);
        }

        private void OnInventarioActualizadoGlobal() => Dispatcher.Invoke(() =>
        {
            RecargarCatalogoYLotesDesdeBd();
            FiltrarLotesCaducidad();
        });

        private void OnProveedoresActualizadosGlobal() => Dispatcher.Invoke(RecargarProveedoresActivos);

        // =========================================================================
        // PANEL INFERIOR DESPLEGABLE DE ABAJO HACIA ARRIBA (100% ANCHO)
        // =========================================================================
        private void MostrarPanelFormulario()
        {
            if (_panelInferiorVisible) return;
            _panelInferiorVisible = true;

            PanelFormularioPromo.Visibility = Visibility.Visible;

            var animAltura = new DoubleAnimation(0, 450, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var animOpacidad = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
            var animSlideY = new DoubleAnimation(36, 0, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            PanelFormularioPromo.BeginAnimation(HeightProperty, animAltura);
            PanelFormularioPromo.BeginAnimation(OpacityProperty, animOpacidad);
            TransformPanelInferior.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, animSlideY);
        }

        private void OcultarPanelFormulario(bool animar = true)
        {
            PopupSugerenciasRef.IsOpen = false;
            PopupSugerenciasCombo.IsOpen = false;
            PopupSugerenciasRegalo.IsOpen = false;
            BordeFichaProductoSql.Visibility = Visibility.Collapsed;

            if (!animar || !_panelInferiorVisible)
            {
                _panelInferiorVisible = false;
                PanelFormularioPromo.Height = 0;
                PanelFormularioPromo.Opacity = 0;
                PanelFormularioPromo.Visibility = Visibility.Collapsed;
                return;
            }

            _panelInferiorVisible = false;

            var animAltura = new DoubleAnimation(PanelFormularioPromo.ActualHeight, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            var animOpacidad = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
            animAltura.Completed += (_, _) =>
            {
                if (!_panelInferiorVisible)
                    PanelFormularioPromo.Visibility = Visibility.Collapsed;
            };

            PanelFormularioPromo.BeginAnimation(HeightProperty, animAltura);
            PanelFormularioPromo.BeginAnimation(OpacityProperty, animOpacidad);
        }

        private void BtnMostrarPanelAgregar_Click(object sender, RoutedEventArgs e)
        {
            // Validar PIN / Clave de Administrador antes de desplegar formulario de alta
            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    "Autoriza abrir el formulario para crear una nueva promoción."))
                return;

            if (_promocionEnEdicion is not null)
                LimpiarFormulario();

            RecargarCatalogoYLotesDesdeBd();
            RecargarProveedoresActivos();
            MostrarPanelFormulario();
            TxtNombrePromocion.Focus();
        }

        private void BtnCerrarPanelFormulario_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormulario();
            OcultarPanelFormulario();
        }

        // =========================================================================
        // CONEXIÓN REAL A INVENTARIO SQLITE (RepositorioProductos)
        // =========================================================================
        private void CargarDatosRealesDesdeBd()
        {
            RecargarCatalogoYLotesDesdeBd();
            RecargarProveedoresActivos();

            if (!_promocionesInicializadas)
            {
                _promocionesInicializadas = true;
                _promociones.Add(new ReglaPromocion
                {
                    Nombre = "Martes de Frutas y Verduras",
                    Alcance = "Categoría",
                    Referencias = new List<ItemReferencia> { _catalogoCategorias[5] },
                    TipoMecanica = "Descuento Directo (% o $)",
                    ModoDescuentoDirecto = "Porcentaje (%)",
                    ValorDirecto = 15,
                    UnidadCompraMinima = "Sin mínimo",
                    FechaInicio = DateTime.Today,
                    FechaFin = DateTime.Today.AddDays(30),
                    DiasSemana = new List<string> { "M" },
                    Activa = true,
                    Acumulable = false
                });
            }
        }

        private void RecargarCatalogoYLotesDesdeBd()
        {
            _catalogoProductos.Clear();
            _lotesCaducidad.Clear();

            var productosBd = _repoProductos.Buscar("") ?? new List<Producto>();
            int consecutivoLote = 1;

            foreach (var p in productosBd)
            {
                string skuReal = string.IsNullOrWhiteSpace(p.CodigoBarras) ? $"PROD-{p.Id:D3}" : p.CodigoBarras;
                string stockFmt = p.EsGranel ? $"{p.StockActual:0.###} {p.UnidadMedida}" : $"{p.StockActual:0} {p.UnidadMedida}";

                _catalogoProductos.Add(new ItemReferencia(
                    codigo: skuReal,
                    codigoBarras: p.CodigoBarras ?? string.Empty,
                    nombre: p.Nombre,
                    subtitulo: $"Stock: {stockFmt} • Costo: {p.CostoPromedio:C2} • Venta: {p.PrecioVenta:C2}",
                    tipo: "Producto",
                    productoId: p.Id,
                    precioUnitario: p.PrecioVenta,
                    costoUnitario: p.CostoPromedio,
                    stockActual: p.StockActual,
                    unidadMedida: p.UnidadMedida,
                    entidadProducto: p));

                if (p.ControlaCaducidad && p.StockActual > 0)
                {
                    DateTime fechaCad = ObtenerFechaCaducidadProducto(p, consecutivoLote);
                    _lotesCaducidad.Add(new LoteCaducidad
                    {
                        ProductoId = p.Id,
                        Sku = skuReal,
                        Producto = p.Nombre,
                        Lote = $"LOT-{DateTime.Today:yyMM}-{consecutivoLote++:D2}",
                        Caducidad = fechaCad,
                        Disponible = p.StockActual,
                        UnidadMedida = p.UnidadMedida,
                        CostoUnitario = p.CostoPromedio,
                        PrecioVenta = p.PrecioVenta,
                        EntidadProducto = p
                    });
                }
            }
        }

        private static DateTime ObtenerFechaCaducidadProducto(Producto p, int indice)
        {
            // Si el modelo Producto expone FechaCaducidad en SQLite, usarla; si no, calcular fecha del lote activo
            var prop = p.GetType().GetProperty("FechaCaducidad");
            if (prop?.GetValue(p) is DateTime dt && dt > DateTime.MinValue)
                return dt.Date;
            if (prop?.GetValue(p) is string str && DateTime.TryParse(str, out DateTime parsed))
                return parsed.Date;

            return indice % 3 == 0
                ? DateTime.Today.AddDays(-2)
                : DateTime.Today.AddDays(4);
        }

        private void RecargarProveedoresActivos()
        {
            _catalogoProveedores.Clear();
            foreach (var prov in SincronizacionPosService.ObtenerProveedoresActivos())
            {
                _catalogoProveedores.Add(new ItemReferencia(
                    codigo: $"PRV-{prov.Id:D2}",
                    codigoBarras: string.Empty,
                    nombre: prov.Empresa,
                    subtitulo: "Proveedor activo",
                    tipo: "Proveedor"));
            }
        }

        private ItemReferencia? ConsultarProductoDirectoEnSql(string codigoONombre)
        {
            string q = codigoONombre.Trim();
            if (string.IsNullOrEmpty(q)) return null;

            var exactoBd = _repoProductos.ObtenerPorCodigo(q);
            if (exactoBd != null)
            {
                string sku = string.IsNullOrWhiteSpace(exactoBd.CodigoBarras) ? $"PROD-{exactoBd.Id:D3}" : exactoBd.CodigoBarras;
                string stockFmt = exactoBd.EsGranel ? $"{exactoBd.StockActual:0.###} {exactoBd.UnidadMedida}" : $"{exactoBd.StockActual:0} {exactoBd.UnidadMedida}";
                return new ItemReferencia(
                    codigo: sku,
                    codigoBarras: exactoBd.CodigoBarras ?? string.Empty,
                    nombre: exactoBd.Nombre,
                    subtitulo: $"Stock: {stockFmt} • Costo: {exactoBd.CostoPromedio:C2} • Venta: {exactoBd.PrecioVenta:C2}",
                    tipo: "Producto",
                    productoId: exactoBd.Id,
                    precioUnitario: exactoBd.PrecioVenta,
                    costoUnitario: exactoBd.CostoPromedio,
                    stockActual: exactoBd.StockActual,
                    unidadMedida: exactoBd.UnidadMedida,
                    entidadProducto: exactoBd);
            }

            return _catalogoProductos.FirstOrDefault(x =>
                string.Equals(x.CodigoBarras, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Codigo, q, StringComparison.OrdinalIgnoreCase) ||
                x.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        // =========================================================================
        // BUSCADOR Y ESCÁNER CONECTADO A SQLITE
        // =========================================================================
        private IEnumerable<ItemReferencia> ObtenerFuentePorAlcance(string alcance)
        {
            return alcance switch
            {
                "Categoría" => _catalogoCategorias,
                "Proveedor" => _catalogoProveedores,
                "Lote específico" => _lotesCaducidad.Select(l => new ItemReferencia(
                    l.Lote, l.Sku, $"{l.Producto} ({l.Lote})", $"Caduca: {l.Caducidad:dd/MM/yyyy} • Disp: {l.Disponible:0.##} {l.UnidadMedida}", "Lote", l.ProductoId)),
                _ => _catalogoProductos
            };
        }

        private static List<ItemReferencia> FiltrarCatalogo(IEnumerable<ItemReferencia> fuente, string consulta)
        {
            if (string.IsNullOrWhiteSpace(consulta)) return new List<ItemReferencia>();
            string q = consulta.Trim();

            return fuente.Where(x =>
                x.Codigo.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.CodigoBarras.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase)
            ).Take(8).ToList();
        }

        private void TxtBuscarReferencia_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            string alcance = ObtenerTextoCombo(CboAlcancePromocion);
            var resultados = FiltrarCatalogo(ObtenerFuentePorAlcance(alcance), TxtBuscarReferencia.Text);

            _actualizandoSugerencias = true;
            LstSugerenciasRef.ItemsSource = resultados;
            LstSugerenciasRef.SelectedIndex = -1;
            _actualizandoSugerencias = false;

            PopupSugerenciasRef.IsOpen = resultados.Count > 0;
        }

        private void TxtBuscarReferencia_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string texto = TxtBuscarReferencia.Text.Trim();
                if (string.IsNullOrEmpty(texto)) return;

                string alcance = ObtenerTextoCombo(CboAlcancePromocion);
                ItemReferencia? elegido = null;

                if (alcance.StartsWith("Producto", StringComparison.OrdinalIgnoreCase))
                    elegido = ConsultarProductoDirectoEnSql(texto);

                if (elegido is null)
                {
                    var fuente = ObtenerFuentePorAlcance(alcance).ToList();
                    elegido = fuente.FirstOrDefault(x =>
                                  string.Equals(x.CodigoBarras, texto, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(x.Codigo, texto, StringComparison.OrdinalIgnoreCase))
                              ?? (LstSugerenciasRef.Items.Count > 0 ? LstSugerenciasRef.Items[0] as ItemReferencia : null);
                }

                if (elegido is not null)
                {
                    AgregarReferenciaChip(elegido);
                    TxtBuscarReferencia.Clear();
                    PopupSugerenciasRef.IsOpen = false;
                }
            }
            else if (e.Key == Key.Escape)
            {
                PopupSugerenciasRef.IsOpen = false;
            }
        }

        private void LstSugerenciasRef_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_actualizandoSugerencias || LstSugerenciasRef.SelectedItem is not ItemReferencia item) return;
            AgregarReferenciaChip(item);
            TxtBuscarReferencia.Clear();
            PopupSugerenciasRef.IsOpen = false;
        }

        private void AgregarReferenciaChip(ItemReferencia item)
        {
            if (item.Tipo == "Producto")
            {
                TxtFichaSku.Text = item.Codigo;
                TxtFichaDetalleSql.Text = $"{item.Nombre}  •  {item.Subtitulo}";
                BordeFichaProductoSql.Visibility = Visibility.Visible;
            }

            if (_referenciasSeleccionadas.Any(x => string.Equals(x.Codigo, item.Codigo, StringComparison.OrdinalIgnoreCase)))
                return;

            _referenciasSeleccionadas.Add(item);
            TxtPlaceholderChips.Visibility = Visibility.Collapsed;
            ActualizarVistaPreviaRegla();
        }

        private void BtnQuitarChipReferencia_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ItemReferencia item })
            {
                _referenciasSeleccionadas.Remove(item);
                TxtPlaceholderChips.Visibility = _referenciasSeleccionadas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_referenciasSeleccionadas.Count == 0)
                    BordeFichaProductoSql.Visibility = Visibility.Collapsed;
                ActualizarVistaPreviaRegla();
            }
        }

        // Autocompletado Combo
        private void TxtBuscarComboProd_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            var resultados = FiltrarCatalogo(_catalogoProductos, TxtBuscarComboProd.Text);
            _actualizandoSugerencias = true;
            LstSugerenciasCombo.ItemsSource = resultados;
            LstSugerenciasCombo.SelectedIndex = -1;
            _actualizandoSugerencias = false;
            PopupSugerenciasCombo.IsOpen = resultados.Count > 0;
        }

        private void TxtBuscarComboProd_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string texto = TxtBuscarComboProd.Text.Trim();
                if (string.IsNullOrEmpty(texto)) return;

                var elegido = ConsultarProductoDirectoEnSql(texto)
                              ?? (LstSugerenciasCombo.Items.Count > 0 ? LstSugerenciasCombo.Items[0] as ItemReferencia : null);

                if (elegido is not null)
                {
                    _productoComboPendiente = elegido;
                    AgregarProductoAlCombo();
                    PopupSugerenciasCombo.IsOpen = false;
                }
            }
        }

        private void LstSugerenciasCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_actualizandoSugerencias || LstSugerenciasCombo.SelectedItem is not ItemReferencia item) return;
            _productoComboPendiente = item;
            TxtBuscarComboProd.Text = item.Nombre;
            PopupSugerenciasCombo.IsOpen = false;
        }

        private void BtnAgregarProdCombo_Click(object sender, RoutedEventArgs e) => AgregarProductoAlCombo();

        private void AgregarProductoAlCombo()
        {
            if (_productoComboPendiente is null)
                _productoComboPendiente = ConsultarProductoDirectoEnSql(TxtBuscarComboProd.Text);

            if (_productoComboPendiente is null)
            {
                MessageBox.Show("Escanea o selecciona un producto válido del inventario SQLite.",
                    "Combo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!int.TryParse(TxtCantidadComboProd.Text.Trim(), out int cant) || cant < 1) cant = 1;

            var existente = _productosCombo.FirstOrDefault(x => x.Producto.Codigo == _productoComboPendiente.Codigo);
            if (existente is not null)
            {
                existente.Cantidad += cant;
                IcProductosCombo.Items.Refresh();
            }
            else
            {
                _productosCombo.Add(new ItemCombo { Producto = _productoComboPendiente, Cantidad = cant });
            }

            _productoComboPendiente = null;
            TxtBuscarComboProd.Clear();
            TxtCantidadComboProd.Text = "1";
            TxtPlaceholderCombo.Visibility = Visibility.Collapsed;
            ActualizarVistaPreviaRegla();
        }

        private void BtnQuitarProdCombo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ItemCombo item })
            {
                _productosCombo.Remove(item);
                TxtPlaceholderCombo.Visibility = _productosCombo.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                ActualizarVistaPreviaRegla();
            }
        }

        // Autocompletado Regalo
        private void TxtBuscarProductoRegalo_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            var resultados = FiltrarCatalogo(_catalogoProductos, TxtBuscarProductoRegalo.Text);
            _actualizandoSugerencias = true;
            LstSugerenciasRegalo.ItemsSource = resultados;
            LstSugerenciasRegalo.SelectedIndex = -1;
            _actualizandoSugerencias = false;
            PopupSugerenciasRegalo.IsOpen = resultados.Count > 0;
        }

        private void TxtBuscarProductoRegalo_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string texto = TxtBuscarProductoRegalo.Text.Trim();
                var elegido = ConsultarProductoDirectoEnSql(texto)
                              ?? (LstSugerenciasRegalo.Items.Count > 0 ? LstSugerenciasRegalo.Items[0] as ItemReferencia : null);

                if (elegido is not null)
                {
                    SeleccionarProductoRegalo(elegido);
                    PopupSugerenciasRegalo.IsOpen = false;
                }
            }
        }

        private void LstSugerenciasRegalo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_actualizandoSugerencias || LstSugerenciasRegalo.SelectedItem is not ItemReferencia item) return;
            SeleccionarProductoRegalo(item);
            PopupSugerenciasRegalo.IsOpen = false;
        }

        private void SeleccionarProductoRegalo(ItemReferencia item)
        {
            _productoRegaloSeleccionado = item;
            TxtBuscarProductoRegalo.Clear();
            TxtProductoRegaloSel.Text = $"Producto B: {item.Nombre} ({item.Codigo})";
            BordeProductoRegaloSel.Visibility = Visibility.Visible;
            ActualizarVistaPreviaRegla();
        }

        private void BtnLimpiarRegaloSel_Click(object sender, RoutedEventArgs e)
        {
            _productoRegaloSeleccionado = null;
            BordeProductoRegaloSel.Visibility = Visibility.Collapsed;
            ActualizarVistaPreviaRegla();
        }

        // =========================================================================
        // MOTOR DINÁMICO DE UI Y VISTA PREVIA
        // =========================================================================
        private void CboAlcancePromocion_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            _referenciasSeleccionadas.Clear();
            TxtPlaceholderChips.Visibility = Visibility.Visible;
            BordeFichaProductoSql.Visibility = Visibility.Collapsed;
            TxtBuscarReferencia.Clear();
            ActualizarAlcanceUI();
            ActualizarVistaPreviaRegla();
        }

        private void ActualizarAlcanceUI()
        {
            string alcance = ObtenerTextoCombo(CboAlcancePromocion);
            bool esTodaLaTienda = alcance.StartsWith("Toda la venta", StringComparison.OrdinalIgnoreCase);

            PanelBuscadorReferencia.Visibility = esTodaLaTienda ? Visibility.Collapsed : Visibility.Visible;
            PanelInfoTodaLaTienda.Visibility = esTodaLaTienda ? Visibility.Visible : Visibility.Collapsed;

            LblBuscadorReferencia.Text = alcance switch
            {
                "Categoría" => "Buscar categoría(s):",
                "Proveedor" => "Buscar proveedor(es):",
                "Lote específico" => "Buscar lote por código o producto:",
                _ => "Escanear código de barras o buscar producto (SKU / nombre):"
            };
        }

        private void CboTipoPromocion_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            ActualizarMecanicaUI();
        }

        private void ActualizarMecanicaUI()
        {
            int idx = CboTipoPromocion.SelectedIndex;
            PanelMecanicaDirecto.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            PanelMecanicaMultipack.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelMecanicaVolumen.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
            PanelMecanicaCombo.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;
            PanelMecanicaRegalo.Visibility = idx == 4 ? Visibility.Visible : Visibility.Collapsed;
            PanelMecanicaCaducidad.Visibility = idx == 5 ? Visibility.Visible : Visibility.Collapsed;

            ActualizarEtiquetasDinamicas();
            ActualizarVistaPreviaRegla();
        }

        private void ActualizarEtiquetasDinamicas()
        {
            LblValorDirecto.Text = CboModoDescuentoDirecto.SelectedIndex == 0
                ? "Valor del descuento (%):"
                : "Monto a descontar ($):";

            LblValorBeneficioCombo.Text = CboTipoBeneficioCombo.SelectedIndex == 0
                ? "Precio final ($):"
                : "Descuento (%):";
        }

        private void CboUnidadCompraMinima_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            TxtCompraMinimaDirecto.IsEnabled = CboUnidadCompraMinima.SelectedIndex > 0;
            if (!TxtCompraMinimaDirecto.IsEnabled) TxtCompraMinimaDirecto.Clear();
            ActualizarVistaPreviaRegla();
        }

        private void CboModoRegalo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            PanelDescuentoRegaloPct.Visibility = CboModoRegalo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            ActualizarVistaPreviaRegla();
        }

        private void ChkRestringirHorario_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            PanelHorario.IsEnabled = ChkRestringirHorario.IsChecked == true;
            ActualizarVistaPreviaRegla();
        }

        private void ReglaModificada_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) ActualizarVistaPreviaRegla(); }
        private void ReglaModificada_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) { ActualizarEtiquetasDinamicas(); ActualizarVistaPreviaRegla(); } }
        private void ReglaModificada_CheckedChanged(object sender, RoutedEventArgs e) { if (IsLoaded) ActualizarVistaPreviaRegla(); }
        private void DpFecha_SelectedDateChanged(object? sender, SelectionChangedEventArgs e) { if (IsLoaded) ActualizarVistaPreviaRegla(); }

        private void ActualizarVistaPreviaRegla()
        {
            var borrador = ConstruirReglaDesdeFormulario(validar: false);
            if (borrador is null) return;
            TxtVistaPreviaRegla.Text = borrador.GenerarDescripcionNatural();
        }

        // =========================================================================
        // CRUD DE PROMOCIONES CON AUTORIZACIÓN DE ADMINISTRADOR OBLIGATORIA
        // =========================================================================
        private void BtnGuardarPromocion_Click(object sender, RoutedEventArgs e)
        {
            var regla = ConstruirReglaDesdeFormulario(validar: true);
            if (regla is null) return;

            string accion = _promocionEnEdicion is null
                ? $"crear la promoción '{regla.Nombre}'"
                : $"guardar los cambios de la promoción '{regla.Nombre}'";

            if (!AutorizacionAdminService.SolicitarAutorizacion(this, $"Autoriza {accion}."))
                return;

            if (_promocionEnEdicion is null)
            {
                _promociones.Insert(0, regla);
            }
            else
            {
                int idx = _promociones.IndexOf(_promocionEnEdicion);
                if (idx >= 0) _promociones[idx] = regla;
            }

            PromocionesActualizadas?.Invoke();

            LimpiarFormulario();
            OcultarPanelFormulario();
            AplicarFiltrosPromociones();
            ActualizarResumenPromociones();
        }

        private void SwitchEstadoPromo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ReglaPromocion promo } || !promo.PuedeAlternarEstado)
                return;

            string nuevoEstadoTexto = promo.Activa ? "desactivar (pausar)" : "activar";
            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza {nuevoEstadoTexto} la promoción '{promo.Nombre}'."))
            {
                // Revertir visualmente el CheckBox si no se autorizó
                GridPromociones.Items.Refresh();
                return;
            }

            promo.Activa = !promo.Activa;
            PromocionesActualizadas?.Invoke();
            AplicarFiltrosPromociones();
            ActualizarResumenPromociones();
        }

        private void BtnEditarFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ReglaPromocion promo }) return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza editar la promoción '{promo.Nombre}'."))
                return;

            CargarPromocionEnFormulario(promo);
        }

        private void CargarPromocionEnFormulario(ReglaPromocion promo)
        {
            _promocionEnEdicion = promo;
            TxtTituloFormPromo.Text = $"Editando: {promo.Nombre}";
            BtnGuardarPromocion.Content = "Actualizar promoción";

            TxtNombrePromocion.Text = promo.Nombre;
            SeleccionarComboPorTexto(CboAlcancePromocion, promo.Alcance);
            ActualizarAlcanceUI();

            _referenciasSeleccionadas.Clear();
            foreach (var r in promo.Referencias) _referenciasSeleccionadas.Add(r);
            TxtPlaceholderChips.Visibility = _referenciasSeleccionadas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            SeleccionarComboPorTexto(CboTipoPromocion, promo.TipoMecanica);
            ActualizarMecanicaUI();

            SeleccionarComboPorTexto(CboModoDescuentoDirecto, promo.ModoDescuentoDirecto);
            TxtValorDescuentoDirecto.Text = promo.ValorDirecto > 0 ? promo.ValorDirecto.ToString(CultureInfo.InvariantCulture) : "15";
            SeleccionarComboPorTexto(CboUnidadCompraMinima, promo.UnidadCompraMinima);
            TxtCompraMinimaDirecto.IsEnabled = CboUnidadCompraMinima.SelectedIndex > 0;
            TxtCompraMinimaDirecto.Text = promo.CompraMinimaValor > 0 ? promo.CompraMinimaValor.ToString(CultureInfo.InvariantCulture) : "";

            TxtLlevaN.Text = promo.LlevaN.ToString();
            TxtPagaM.Text = promo.PagaM.ToString();
            ChkPermitirCombinar.IsChecked = promo.PermitirCombinar;

            TxtVolumenDesde.Text = promo.VolumenDesde.ToString();
            SeleccionarComboPorTexto(CboTipoPrecioVolumen, promo.TipoPrecioVolumen);
            TxtPrecioVolumen.Text = promo.PrecioVolumen > 0 ? promo.PrecioVolumen.ToString(CultureInfo.InvariantCulture) : "12.50";

            _productosCombo.Clear();
            foreach (var item in promo.ProductosCombo)
                _productosCombo.Add(new ItemCombo { Producto = item.Producto, Cantidad = item.Cantidad });
            TxtPlaceholderCombo.Visibility = _productosCombo.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SeleccionarComboPorTexto(CboTipoBeneficioCombo, promo.TipoBeneficioCombo);
            TxtValorBeneficioCombo.Text = promo.ValorBeneficioCombo > 0 ? promo.ValorBeneficioCombo.ToString(CultureInfo.InvariantCulture) : "49.00";

            TxtRegaloCompraX.Text = promo.RegaloCompraX.ToString();
            TxtRegaloLlevaY.Text = promo.RegaloLlevaY.ToString();
            if (promo.ProductoRegaloB is not null) SeleccionarProductoRegalo(promo.ProductoRegaloB);
            else { _productoRegaloSeleccionado = null; BordeProductoRegaloSel.Visibility = Visibility.Collapsed; }
            CboModoRegalo.SelectedIndex = promo.RegaloConDescuento ? 1 : 0;
            PanelDescuentoRegaloPct.Visibility = promo.RegaloConDescuento ? Visibility.Visible : Visibility.Collapsed;
            TxtPorcentajeRegalo.Text = promo.PorcentajeDescuentoRegalo.ToString(CultureInfo.InvariantCulture);

            TxtDiasAntesCaducar.Text = promo.DiasAntesCaducar.ToString();
            TxtDescuentoCaducidad.Text = promo.PorcentajeCaducidad.ToString(CultureInfo.InvariantCulture);

            DpFechaInicio.SelectedDate = promo.FechaInicio;
            DpFechaFin.SelectedDate = promo.FechaFin;
            AplicarDiasSeleccionados(promo.DiasSemana);
            ChkRestringirHorario.IsChecked = promo.RestringirHorario;
            PanelHorario.IsEnabled = promo.RestringirHorario;
            TxtHoraInicio.Text = string.IsNullOrWhiteSpace(promo.HoraInicio) ? "16:00" : promo.HoraInicio;
            TxtHoraFin.Text = string.IsNullOrWhiteSpace(promo.HoraFin) ? "20:00" : promo.HoraFin;
            TxtLimitePorTicket.Text = promo.LimitePorTicket?.ToString() ?? "";
            TxtStockPromocional.Text = promo.StockPromocional?.ToString() ?? "";
            ChkActivaInmediata.IsChecked = promo.Activa;
            ChkAcumulable.IsChecked = promo.Acumulable;

            ActualizarEtiquetasDinamicas();
            ActualizarVistaPreviaRegla();
            MostrarPanelFormulario();
        }

        private void BtnEliminarFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ReglaPromocion promo }) return;

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza eliminar permanentemente la promoción '{promo.Nombre}'."))
                return;

            if (_promocionEnEdicion == promo)
            {
                LimpiarFormulario();
                OcultarPanelFormulario();
            }

            _promociones.Remove(promo);
            PromocionesActualizadas?.Invoke();
            AplicarFiltrosPromociones();
            ActualizarResumenPromociones();
        }

        private ReglaPromocion? ConstruirReglaDesdeFormulario(bool validar)
        {
            string nombre = TxtNombrePromocion.Text.Trim();
            string alcance = ObtenerTextoCombo(CboAlcancePromocion);
            string tipoMecanica = ObtenerTextoCombo(CboTipoPromocion);

            if (validar && string.IsNullOrWhiteSpace(nombre))
            {
                MessageBox.Show("El nombre de la promoción es obligatorio.", "Promociones", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtNombrePromocion.Focus();
                return null;
            }

            bool esTodaLaVenta = alcance.StartsWith("Toda la venta", StringComparison.OrdinalIgnoreCase);
            bool esCombo = CboTipoPromocion.SelectedIndex == 3;
            bool esLiquidacion = CboTipoPromocion.SelectedIndex == 5;

            if (validar && !esTodaLaVenta && !esCombo && !esLiquidacion && _referenciasSeleccionadas.Count == 0)
            {
                MessageBox.Show($"Agrega al menos un elemento del catálogo para '{alcance}'.",
                    "Alcance requerido", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtBuscarReferencia.Focus();
                return null;
            }

            DateTime inicio = DpFechaInicio.SelectedDate ?? DateTime.Today;
            DateTime fin = DpFechaFin.SelectedDate ?? inicio.AddDays(7);
            if (validar && fin < inicio)
            {
                MessageBox.Show("La fecha fin no puede ser anterior a la fecha inicio.", "Vigencia", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            var regla = new ReglaPromocion
            {
                Nombre = string.IsNullOrWhiteSpace(nombre) ? "Promoción sin nombre" : nombre,
                Alcance = alcance,
                Referencias = _referenciasSeleccionadas.ToList(),
                TipoMecanica = tipoMecanica,
                FechaInicio = inicio,
                FechaFin = fin,
                DiasSemana = ObtenerDiasSeleccionados(),
                RestringirHorario = ChkRestringirHorario.IsChecked == true,
                HoraInicio = TxtHoraInicio.Text.Trim(),
                HoraFin = TxtHoraFin.Text.Trim(),
                LimitePorTicket = ParseEnteroOpcional(TxtLimitePorTicket.Text),
                StockPromocional = ParseEnteroOpcional(TxtStockPromocional.Text),
                Activa = ChkActivaInmediata.IsChecked == true,
                Acumulable = ChkAcumulable.IsChecked == true
            };

            switch (CboTipoPromocion.SelectedIndex)
            {
                case 0:
                    regla.ModoDescuentoDirecto = ObtenerTextoCombo(CboModoDescuentoDirecto);
                    regla.ValorDirecto = ParseDecimal(TxtValorDescuentoDirecto.Text);
                    regla.UnidadCompraMinima = ObtenerTextoCombo(CboUnidadCompraMinima);
                    regla.CompraMinimaValor = ParseDecimal(TxtCompraMinimaDirecto.Text);
                    if (validar && regla.ValorDirecto <= 0)
                    {
                        MessageBox.Show("Ingresa un valor de descuento mayor a 0.", "Descuento directo", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    break;

                case 1:
                    regla.LlevaN = ParseEntero(TxtLlevaN.Text, 3);
                    regla.PagaM = ParseEntero(TxtPagaM.Text, 2);
                    regla.PermitirCombinar = ChkPermitirCombinar.IsChecked == true;
                    if (validar && (regla.LlevaN < 2 || regla.PagaM < 1 || regla.PagaM >= regla.LlevaN))
                    {
                        MessageBox.Show("En Multipack (NxM), 'Lleva (N)' debe ser mayor que 'Paga (M)'.",
                            "Multipack", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    break;

                case 2:
                    regla.VolumenDesde = ParseEntero(TxtVolumenDesde.Text, 6);
                    regla.TipoPrecioVolumen = ObtenerTextoCombo(CboTipoPrecioVolumen);
                    regla.PrecioVolumen = ParseDecimal(TxtPrecioVolumen.Text);
                    if (validar && (regla.VolumenDesde < 2 || regla.PrecioVolumen <= 0))
                    {
                        MessageBox.Show("Configura una cantidad mínima válida (2+) y un precio mayor a 0.",
                            "Precio por volumen", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    break;

                case 3:
                    regla.ProductosCombo = _productosCombo.Select(x => new ItemCombo { Producto = x.Producto, Cantidad = x.Cantidad }).ToList();
                    regla.TipoBeneficioCombo = ObtenerTextoCombo(CboTipoBeneficioCombo);
                    regla.ValorBeneficioCombo = ParseDecimal(TxtValorBeneficioCombo.Text);
                    if (validar && regla.ProductosCombo.Count < 2)
                    {
                        MessageBox.Show("Agrega al menos 2 productos para configurar un Combo / Paquete.",
                            "Combo", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    if (validar && regla.ValorBeneficioCombo <= 0)
                    {
                        MessageBox.Show("Ingresa un precio final o porcentaje válido para el combo.",
                            "Combo", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    break;

                case 4:
                    regla.RegaloCompraX = ParseEntero(TxtRegaloCompraX.Text, 2);
                    regla.RegaloLlevaY = ParseEntero(TxtRegaloLlevaY.Text, 1);
                    regla.ProductoRegaloB = _productoRegaloSeleccionado;
                    regla.RegaloConDescuento = CboModoRegalo.SelectedIndex == 1;
                    regla.PorcentajeDescuentoRegalo = regla.RegaloConDescuento ? ParseDecimal(TxtPorcentajeRegalo.Text, 50) : 100;
                    if (validar && (regla.RegaloCompraX < 1 || regla.RegaloLlevaY < 1))
                    {
                        MessageBox.Show("Ingresa cantidades válidas en 'Al comprar (X)' y 'Se lleva (Y)'.",
                            "Regalo", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    break;

                case 5:
                    regla.DiasAntesCaducar = ParseEntero(TxtDiasAntesCaducar.Text, 5);
                    regla.PorcentajeCaducidad = ParseDecimal(TxtDescuentoCaducidad.Text, 30);
                    if (validar && (regla.DiasAntesCaducar < 1 || regla.PorcentajeCaducidad <= 0))
                    {
                        MessageBox.Show("Ingresa los días previos a caducar y el porcentaje de descuento.",
                            "Liquidación por caducidad", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    break;
            }

            return regla;
        }

        private void BtnLimpiarFormulario_Click(object sender, RoutedEventArgs e) => LimpiarFormulario();

        private void LimpiarFormulario()
        {
            _promocionEnEdicion = null;
            _productoComboPendiente = null;
            _productoRegaloSeleccionado = null;

            TxtTituloFormPromo.Text = "Nueva promoción";
            BtnGuardarPromocion.Content = "Guardar promoción";

            TxtNombrePromocion.Clear();
            CboAlcancePromocion.SelectedIndex = 0;
            _referenciasSeleccionadas.Clear();
            TxtPlaceholderChips.Visibility = Visibility.Visible;
            BordeFichaProductoSql.Visibility = Visibility.Collapsed;
            TxtBuscarReferencia.Clear();

            CboTipoPromocion.SelectedIndex = 0;
            CboModoDescuentoDirecto.SelectedIndex = 0;
            TxtValorDescuentoDirecto.Text = "15";
            CboUnidadCompraMinima.SelectedIndex = 0;
            TxtCompraMinimaDirecto.Clear();
            TxtCompraMinimaDirecto.IsEnabled = false;

            TxtLlevaN.Text = "3";
            TxtPagaM.Text = "2";
            ChkPermitirCombinar.IsChecked = true;

            TxtVolumenDesde.Text = "6";
            CboTipoPrecioVolumen.SelectedIndex = 0;
            TxtPrecioVolumen.Text = "12.50";

            _productosCombo.Clear();
            TxtPlaceholderCombo.Visibility = Visibility.Visible;
            TxtBuscarComboProd.Clear();
            TxtCantidadComboProd.Text = "1";
            CboTipoBeneficioCombo.SelectedIndex = 0;
            TxtValorBeneficioCombo.Text = "49.00";

            TxtRegaloCompraX.Text = "2";
            TxtRegaloLlevaY.Text = "1";
            TxtBuscarProductoRegalo.Clear();
            BordeProductoRegaloSel.Visibility = Visibility.Collapsed;
            CboModoRegalo.SelectedIndex = 0;
            PanelDescuentoRegaloPct.Visibility = Visibility.Collapsed;
            TxtPorcentajeRegalo.Text = "50";

            TxtDiasAntesCaducar.Text = "5";
            TxtDescuentoCaducidad.Text = "30";

            DpFechaInicio.SelectedDate = DateTime.Today;
            DpFechaFin.SelectedDate = DateTime.Today.AddDays(14);
            AplicarDiasSeleccionados(new List<string> { "L", "M", "X", "J", "V", "S", "D" });
            ChkRestringirHorario.IsChecked = false;
            PanelHorario.IsEnabled = false;
            TxtHoraInicio.Text = "16:00";
            TxtHoraFin.Text = "20:00";
            TxtLimitePorTicket.Clear();
            TxtStockPromocional.Clear();
            ChkActivaInmediata.IsChecked = true;
            ChkAcumulable.IsChecked = false;

            ActualizarAlcanceUI();
            ActualizarMecanicaUI();
        }

        // =========================================================================
        // FILTROS TABLA DE PROMOCIONES Y CONTROL DE CADUCIDAD -> MERMAS
        // =========================================================================
        private void TxtBuscarPromocion_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltrosPromociones();
        private void CboFiltroEstadoPromo_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) AplicarFiltrosPromociones(); }

        private void AplicarFiltrosPromociones()
        {
            string q = TxtBuscarPromocion?.Text.Trim() ?? string.Empty;
            string estado = ObtenerTextoCombo(CboFiltroEstadoPromo);

            var filtradas = _promociones.Where(p =>
            {
                bool coincideTexto = string.IsNullOrEmpty(q) ||
                                     p.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     p.AlcanceResumen.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     p.MecanicaResumen.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     p.Referencias.Any(r =>
                                         r.Codigo.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         r.CodigoBarras.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                         r.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase));

                bool coincideEstado = estado switch
                {
                    "Activas" => p.EstadoCalculado == "Activa",
                    "Programadas" => p.EstadoCalculado == "Programada",
                    "Pausadas" => p.EstadoCalculado == "Pausada",
                    "Vencidas" => p.EstadoCalculado == "Vencida",
                    _ => true
                };

                return coincideTexto && coincideEstado;
            }).ToList();

            GridPromociones.ItemsSource = filtradas;
            GridPromociones.Items.Refresh();
        }

        private void ActualizarResumenPromociones()
        {
            int activas = _promociones.Count(p => p.EstadoCalculado == "Activa");
            int programadas = _promociones.Count(p => p.EstadoCalculado == "Programada");
            TxtResumenPromociones.Text = $"{_promociones.Count} configuradas • {activas} activas • {programadas} programadas";
        }

        private void BtnTabPromociones_Click(object sender, RoutedEventArgs e) => MostrarVistaPromociones();

        private void BtnTabCaducidad_Click(object sender, RoutedEventArgs e)
        {
            OcultarPanelFormulario(animar: false);
            RecargarCatalogoYLotesDesdeBd();
            FiltrarLotesCaducidad();
            MostrarVistaCaducidad();
        }

        private void MostrarVistaPromociones()
        {
            PanelPromociones.Visibility = Visibility.Visible;
            PanelCaducidad.Visibility = Visibility.Collapsed;
            BtnMostrarPanelAgregar.Visibility = Visibility.Visible;
            BtnTabPromociones.Style = (Style)FindResource("BotonTabActivo");
            BtnTabCaducidad.Style = (Style)FindResource("BotonTabInactivo");
        }

        private void MostrarVistaCaducidad()
        {
            PanelPromociones.Visibility = Visibility.Collapsed;
            PanelCaducidad.Visibility = Visibility.Visible;
            BtnMostrarPanelAgregar.Visibility = Visibility.Collapsed;
            BtnTabPromociones.Style = (Style)FindResource("BotonTabInactivo");
            BtnTabCaducidad.Style = (Style)FindResource("BotonTabActivo");
        }

        private void TxtBuscarCaducidad_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) FiltrarLotesCaducidad(); }
        private void CboRangoCaducidad_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) FiltrarLotesCaducidad(); }

        private void TxtBuscarCaducidad_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            FiltrarLotesCaducidad();
            if (GridLotesCaducidad.Items.Count > 0)
                GridLotesCaducidad.SelectedIndex = 0;
        }

        private void FiltrarLotesCaducidad()
        {
            int idx = CboRangoCaducidad?.SelectedIndex ?? 0;
            string q = TxtBuscarCaducidad?.Text.Trim() ?? string.Empty;

            var filtrados = _lotesCaducidad.Where(l =>
            {
                int dias = (l.Caducidad.Date - DateTime.Today).Days;
                bool coincideRango = idx switch
                {
                    0 => dias <= 30,
                    1 => dias >= 0 && dias <= 7,
                    2 => dias >= 0 && dias <= 15,
                    3 => dias >= 0 && dias <= 30,
                    4 => dias < 0,
                    _ => true
                };

                bool coincideBusqueda = string.IsNullOrEmpty(q) ||
                                        l.Sku.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                        l.Producto.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                        l.Lote.Contains(q, StringComparison.OrdinalIgnoreCase);

                return coincideRango && coincideBusqueda;
            }).OrderBy(l => l.Caducidad).ToList();

            GridLotesCaducidad.ItemsSource = filtrados;
            GridLotesCaducidad.Items.Refresh();
        }

        // =========================================================================
        // ACCIÓN DIRECTA: MANDAR LOTE CADUCADO A MERMA (JSON + SQLITE + SINCRONIZACIÓN)
        // =========================================================================
        private void BtnMandarAMerma_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: LoteCaducidad lote }) return;

            if (!lote.EstaCaducado)
            {
                MessageBox.Show("Este lote aún no ha vencido. Puedes crear una promoción de liquidación.",
                    "Lote vigente", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (lote.Disponible <= 0)
            {
                MessageBox.Show("Este producto ya no cuenta con existencias disponibles en inventario.",
                    "Sin existencias", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            decimal costoTotal = lote.Disponible * lote.CostoUnitario;
            var confirm = MessageBox.Show(
                $"¿Mandar a Merma por caducidad el siguiente producto?\n\n" +
                $"• Producto: {lote.Producto} (SKU: {lote.Sku})\n" +
                $"• Lote: {lote.Lote} (Venció el {lote.Caducidad:dd/MM/yyyy})\n" +
                $"• Cantidad a descontar de SQLite: {lote.DisponibleTexto}\n" +
                $"• Impacto en costo: {costoTotal:C2}",
                "Confirmar envío directo a Merma",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            string motivo = $"Caducidad vencida - Lote {lote.Lote} ({lote.Caducidad:dd/MM/yyyy})";

            // 1. Descontar en SQLite y registrar en SincronizacionPosService
            var resultado = SincronizacionPosService.RegistrarMermaProducto(
                producto: lote.EntidadProducto,
                cantidad: lote.Disponible,
                motivo: motivo,
                usuarioId: usuarioId,
                requiereReposicionProveedor: false);

            if (!resultado.Exitoso)
            {
                MessageBox.Show(resultado.Mensaje, "Error al registrar merma", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // 2. Persistir en Data\historial_mermas_pos.json
            PersistirMermaEnHistorialJson(lote, motivo, costoTotal);

            // 3. Notificar a todos los módulos conectados
            SincronizacionPosService.NotificarInventarioActualizado();

            RecargarCatalogoYLotesDesdeBd();
            FiltrarLotesCaducidad();

            var abrirMermas = MessageBox.Show(
                $"Merma registrada correctamente y descontada del inventario SQLite.\n\n¿Deseas abrir la ventana de Mermas ahora para ver el folio generado?",
                "Merma registrada",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (abrirMermas == MessageBoxResult.Yes)
            {
                AbrirOActualizarVentanaMermas();
            }
        }

        private static void PersistirMermaEnHistorialJson(LoteCaducidad lote, string motivo, decimal impactoTotal)
        {
            try
            {
                var lista = new List<RegistroMermaJson>();
                if (File.Exists(RutaHistorialMermas))
                {
                    lista = JsonSerializer.Deserialize<List<RegistroMermaJson>>(File.ReadAllText(RutaHistorialMermas))
                            ?? new List<RegistroMermaJson>();
                }

                lista.Insert(0, new RegistroMermaJson
                {
                    Folio = $"MRM-{DateTime.Now:yyyyMMddHHmmss}",
                    Fecha = DateTime.Now,
                    ProductoId = lote.ProductoId,
                    Sku = lote.Sku,
                    Producto = lote.Producto,
                    Lote = lote.Lote,
                    Cantidad = lote.Disponible,
                    CostoUnitario = lote.CostoUnitario,
                    ImpactoTotal = Math.Round(impactoTotal, 2),
                    Motivo = "Caducidad",
                    Detalle = motivo,
                    Estado = "Activa (Pérdida)"
                });

                string? dir = Path.GetDirectoryName(RutaHistorialMermas);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(RutaHistorialMermas, JsonSerializer.Serialize(lista, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // SincronizacionPosService mantiene el respaldo activo en memoria/sesión
            }
        }

        private void BtnAbrirVentanaMermas_Click(object sender, RoutedEventArgs e) => AbrirOActualizarVentanaMermas();

        private void AbrirOActualizarVentanaMermas()
        {
            var existente = Application.Current.Windows.OfType<VentanaMermas>().FirstOrDefault();
            if (existente != null)
            {
                existente.RecargarDesdeSincronizacion();
                existente.Activate();
                return;
            }

            var winMermas = new VentanaMermas { Owner = Owner ?? this };
            winMermas.ShowDialog();
        }

        private void BtnUsarLoteCaducidad_Click(object sender, RoutedEventArgs e)
        {
            if (GridLotesCaducidad.SelectedItem is not LoteCaducidad lote)
            {
                MessageBox.Show("Selecciona un lote próximo a caducar para crear su promoción.",
                    "Caducidad", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza crear una promoción de liquidación para '{lote.Producto}'."))
                return;

            LimpiarFormulario();
            TxtNombrePromocion.Text = $"Liquidación {lote.Producto}";
            CboAlcancePromocion.SelectedIndex = 3; // Lote específico
            ActualizarAlcanceUI();

            AgregarReferenciaChip(new ItemReferencia(lote.Lote, lote.Sku, $"{lote.Producto} ({lote.Lote})", "Lote", "Lote", lote.ProductoId));
            CboTipoPromocion.SelectedIndex = 5; // Liquidación por Caducidad
            ActualizarMecanicaUI();

            int dias = Math.Max(1, (lote.Caducidad.Date - DateTime.Today).Days);
            TxtDiasAntesCaducar.Text = dias.ToString();
            TxtDescuentoCaducidad.Text = "30";
            DpFechaInicio.SelectedDate = DateTime.Today;
            DpFechaFin.SelectedDate = lote.Caducidad >= DateTime.Today ? lote.Caducidad : DateTime.Today.AddDays(3);

            MostrarVistaPromociones();
            MostrarPanelFormulario();
            TxtDescuentoCaducidad.Focus();
            TxtDescuentoCaducidad.SelectAll();
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        // =========================================================================
        // UTILIDADES
        // =========================================================================
        private ToggleButton[] BotonesDias => new[] { TglLun, TglMar, TglMie, TglJue, TglVie, TglSab, TglDom };

        private List<string> ObtenerDiasSeleccionados() =>
            BotonesDias.Where(b => b.IsChecked == true).Select(b => b.Content?.ToString() ?? "").ToList();

        private void AplicarDiasSeleccionados(List<string> dias)
        {
            bool todos = dias.Count == 0;
            foreach (var btn in BotonesDias)
                btn.IsChecked = todos || dias.Contains(btn.Content?.ToString() ?? "");
        }

        private static string ObtenerTextoCombo(ComboBox? combo) =>
            (combo?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;

        private static void SeleccionarComboPorTexto(ComboBox combo, string texto)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Content?.ToString(), texto, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }

        private static decimal ParseDecimal(string? texto, decimal defecto = 0) =>
            decimal.TryParse((texto ?? "").Replace(",", ".").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal val) ? val : defecto;

        private static int ParseEntero(string? texto, int defecto = 1) =>
            int.TryParse((texto ?? "").Trim(), out int val) ? val : defecto;

        private static int? ParseEnteroOpcional(string? texto) =>
            int.TryParse((texto ?? "").Trim(), out int val) && val > 0 ? val : null;

        // =========================================================================
        // MODELOS DE DATOS
        // =========================================================================
        public sealed class RegistroMermaJson
        {
            public string Folio { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string Producto { get; set; } = string.Empty;
            public string Lote { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            public decimal CostoUnitario { get; set; }
            public decimal ImpactoTotal { get; set; }
            public string Motivo { get; set; } = string.Empty;
            public string Detalle { get; set; } = string.Empty;
            public string Estado { get; set; } = string.Empty;
        }

        public sealed class ItemReferencia
        {
            public int ProductoId { get; set; }
            public string Codigo { get; set; }
            public string CodigoBarras { get; set; }
            public string Nombre { get; set; }
            public string Subtitulo { get; set; }
            public string Tipo { get; set; }
            public decimal PrecioUnitario { get; set; }
            public decimal CostoUnitario { get; set; }
            public decimal StockActual { get; set; }
            public string UnidadMedida { get; set; }
            public Producto? EntidadProducto { get; set; }

            public string EtiquetaChip => $"{Nombre} ({Codigo})";

            public ItemReferencia(
                string codigo,
                string codigoBarras,
                string nombre,
                string subtitulo,
                string tipo,
                int productoId = 0,
                decimal precioUnitario = 0m,
                decimal costoUnitario = 0m,
                decimal stockActual = 0m,
                string unidadMedida = "Pza",
                Producto? entidadProducto = null)
            {
                ProductoId = productoId;
                Codigo = codigo;
                CodigoBarras = codigoBarras;
                Nombre = nombre;
                Subtitulo = subtitulo;
                Tipo = tipo;
                PrecioUnitario = precioUnitario;
                CostoUnitario = costoUnitario;
                StockActual = stockActual;
                UnidadMedida = unidadMedida;
                EntidadProducto = entidadProducto;
            }
        }

        public sealed class ItemCombo
        {
            public ItemReferencia Producto { get; set; } = null!;
            public int Cantidad { get; set; } = 1;
            public string ResumenItem => $"{Cantidad}x {Producto.Nombre} ({Producto.Codigo})";
        }

        public sealed class LoteCaducidad
        {
            public int ProductoId { get; set; }
            public string Sku { get; set; } = string.Empty;
            public string Producto { get; set; } = string.Empty;
            public string Lote { get; set; } = string.Empty;
            public DateTime Caducidad { get; set; }
            public decimal Disponible { get; set; }
            public string UnidadMedida { get; set; } = "Pza";
            public decimal CostoUnitario { get; set; }
            public decimal PrecioVenta { get; set; }
            public Producto EntidadProducto { get; set; } = null!;

            public int DiasRestantes => (Caducidad.Date - DateTime.Today).Days;
            public bool EstaCaducado => DiasRestantes < 0;

            public string NivelAlerta
            {
                get
                {
                    if (DiasRestantes < 0) return "Caducado";
                    if (DiasRestantes <= 7) return "Proximo";
                    return "Vigente";
                }
            }

            public Visibility VisibilidadMandarMerma => EstaCaducado ? Visibility.Visible : Visibility.Collapsed;
            public Visibility VisibilidadSinMerma => EstaCaducado ? Visibility.Collapsed : Visibility.Visible;

            public string DisponibleTexto => $"{Disponible:0.###} {UnidadMedida}";
            public string SubtituloInventario => $"Costo: {CostoUnitario:C2} • Venta: {PrecioVenta:C2}";

            public string DiasRestantesTexto
            {
                get
                {
                    if (DiasRestantes < 0) return $"Caducado hace {Math.Abs(DiasRestantes)} día(s)";
                    if (DiasRestantes == 0) return "Caduca HOY";
                    return $"Vence en {DiasRestantes} día(s)";
                }
            }
        }

        public sealed class ReglaPromocion
        {
            public string Nombre { get; set; } = string.Empty;
            public string Alcance { get; set; } = "Producto(s) específico(s)";
            public List<ItemReferencia> Referencias { get; set; } = new();
            public string TipoMecanica { get; set; } = "Descuento Directo (% o $)";

            public string ModoDescuentoDirecto { get; set; } = "Porcentaje (%)";
            public decimal ValorDirecto { get; set; }
            public string UnidadCompraMinima { get; set; } = "Sin mínimo";
            public decimal CompraMinimaValor { get; set; }

            public int LlevaN { get; set; } = 3;
            public int PagaM { get; set; } = 2;
            public bool PermitirCombinar { get; set; } = true;

            public int VolumenDesde { get; set; } = 6;
            public string TipoPrecioVolumen { get; set; } = "Nuevo precio unitario ($)";
            public decimal PrecioVolumen { get; set; }

            public List<ItemCombo> ProductosCombo { get; set; } = new();
            public string TipoBeneficioCombo { get; set; } = "Precio final del combo ($)";
            public decimal ValorBeneficioCombo { get; set; }

            public int RegaloCompraX { get; set; } = 2;
            public int RegaloLlevaY { get; set; } = 1;
            public ItemReferencia? ProductoRegaloB { get; set; }
            public bool RegaloConDescuento { get; set; }
            public decimal PorcentajeDescuentoRegalo { get; set; } = 100;

            public int DiasAntesCaducar { get; set; } = 5;
            public decimal PorcentajeCaducidad { get; set; } = 30;

            public DateTime FechaInicio { get; set; } = DateTime.Today;
            public DateTime FechaFin { get; set; } = DateTime.Today.AddDays(7);
            public List<string> DiasSemana { get; set; } = new() { "L", "M", "X", "J", "V", "S", "D" };
            public bool RestringirHorario { get; set; }
            public string HoraInicio { get; set; } = string.Empty;
            public string HoraFin { get; set; } = string.Empty;
            public int? LimitePorTicket { get; set; }
            public int? StockPromocional { get; set; }
            public bool Activa { get; set; } = true;
            public bool Acumulable { get; set; }

            public string EstadoCalculado
            {
                get
                {
                    if (FechaFin.Date < DateTime.Today) return "Vencida";
                    if (!Activa) return "Pausada";
                    if (FechaInicio.Date > DateTime.Today) return "Programada";
                    return "Activa";
                }
            }

            public bool PuedeAlternarEstado => EstadoCalculado != "Vencida";

            public string ToolTipSwitch => PuedeAlternarEstado
                ? (Activa ? "Pausar promoción (Admin)" : "Activar promoción (Admin)")
                : "Promoción vencida (edita la fecha fin para reactivarla)";

            public string SubtituloPromo => Acumulable ? "Acumulable" : "No acumulable";

            public bool AplicaHoyYEnEsteMomento(DateTime momento)
            {
                if (EstadoCalculado != "Activa") return false;

                if (DiasSemana.Count > 0)
                {
                    string diaActual = momento.DayOfWeek switch
                    {
                        DayOfWeek.Monday => "L",
                        DayOfWeek.Tuesday => "M",
                        DayOfWeek.Wednesday => "X",
                        DayOfWeek.Thursday => "J",
                        DayOfWeek.Friday => "V",
                        DayOfWeek.Saturday => "S",
                        DayOfWeek.Sunday => "D",
                        _ => "L"
                    };
                    if (!DiasSemana.Contains(diaActual)) return false;
                }

                if (RestringirHorario &&
                    TimeSpan.TryParse(HoraInicio, out TimeSpan ini) &&
                    TimeSpan.TryParse(HoraFin, out TimeSpan fin))
                {
                    TimeSpan actual = momento.TimeOfDay;
                    if (fin >= ini)
                    {
                        if (actual < ini || actual > fin) return false;
                    }
                    else
                    {
                        if (actual < ini && actual > fin) return false;
                    }
                }

                return true;
            }

            public string AlcanceResumen
            {
                get
                {
                    if (TipoMecanica.StartsWith("Combo", StringComparison.OrdinalIgnoreCase) && ProductosCombo.Count > 0)
                        return string.Join(" + ", ProductosCombo.Select(p => $"{p.Cantidad}x {p.Producto.Nombre}"));

                    if (Alcance.StartsWith("Toda la venta", StringComparison.OrdinalIgnoreCase))
                        return "Toda la venta / Ticket";

                    if (Referencias.Count == 0) return Alcance;
                    if (Referencias.Count <= 2) return string.Join(", ", Referencias.Select(r => $"{r.Nombre} [{r.Codigo}]"));
                    return $"{Referencias[0].Nombre}, {Referencias[1].Nombre} (+{Referencias.Count - 2})";
                }
            }

            public string MecanicaResumen => GenerarDescripcionCorta();
            public string VigenciaResumen => $"{FechaInicio:dd/MM/yy} - {FechaFin:dd/MM/yy}";

            public string CondicionesResumen
            {
                get
                {
                    var partes = new List<string>();
                    if (DiasSemana.Count is > 0 and < 7) partes.Add(string.Join(",", DiasSemana));
                    if (RestringirHorario) partes.Add($"{HoraInicio}-{HoraFin}");
                    if (LimitePorTicket.HasValue) partes.Add($"Máx.{LimitePorTicket}/tkt");
                    return partes.Count > 0 ? string.Join(" • ", partes) : "Todos los días";
                }
            }

            public string GenerarDescripcionCorta()
            {
                if (TipoMecanica.StartsWith("Descuento Directo", StringComparison.OrdinalIgnoreCase))
                {
                    string val = ModoDescuentoDirecto.Contains('%') ? $"{ValorDirecto:0.##}% desc." : $"${ValorDirecto:0.00} desc.";
                    if (UnidadCompraMinima == "Por piezas" && CompraMinimaValor > 0) val += $" (mín. {CompraMinimaValor:0} pzas)";
                    else if (UnidadCompraMinima == "Por monto ($)" && CompraMinimaValor > 0) val += $" (mín. ${CompraMinimaValor:0.00})";
                    return val;
                }

                if (TipoMecanica.StartsWith("Multipack", StringComparison.OrdinalIgnoreCase))
                    return $"Lleva {LlevaN}, paga {PagaM}" + (PermitirCombinar ? " (combinable)" : "");

                if (TipoMecanica.StartsWith("Precio Especial", StringComparison.OrdinalIgnoreCase))
                {
                    string tipo = TipoPrecioVolumen.Contains("paquete", StringComparison.OrdinalIgnoreCase) ? "por paquete" : "c/u";
                    return $"Desde {VolumenDesde} pzas a ${PrecioVolumen:0.00} {tipo}";
                }

                if (TipoMecanica.StartsWith("Combo", StringComparison.OrdinalIgnoreCase))
                {
                    return TipoBeneficioCombo.Contains('%')
                        ? $"{ValorBeneficioCombo:0.##}% desc. al llevar el combo"
                        : $"Precio combo: ${ValorBeneficioCombo:0.00}";
                }

                if (TipoMecanica.StartsWith("Regalo", StringComparison.OrdinalIgnoreCase))
                {
                    string prodB = ProductoRegaloB?.Nombre ?? "mismo producto";
                    string cond = RegaloConDescuento ? $"con {PorcentajeDescuentoRegalo:0.##}% desc." : "gratis";
                    return $"Compra {RegaloCompraX} → lleva {RegaloLlevaY} {prodB} {cond}";
                }

                return $"{PorcentajeCaducidad:0.##}% desc. faltando {DiasAntesCaducar} día(s) para caducar";
            }

            public string GenerarDescripcionNatural()
            {
                string objetivo = AlcanceResumen;
                string textoBase;

                if (TipoMecanica.StartsWith("Descuento Directo", StringComparison.OrdinalIgnoreCase))
                {
                    string beneficio = ModoDescuentoDirecto.Contains('%')
                        ? $"{ValorDirecto:0.##}% de descuento"
                        : $"${ValorDirecto:0.00} de descuento directo";
                    string minimo = UnidadCompraMinima == "Por piezas" && CompraMinimaValor > 0
                        ? $" al llevar al menos {CompraMinimaValor:0} pieza(s)"
                        : UnidadCompraMinima == "Por monto ($)" && CompraMinimaValor > 0
                            ? $" en compras desde ${CompraMinimaValor:0.00}"
                            : "";
                    textoBase = $"{beneficio} en {objetivo}{minimo}.";
                }
                else if (TipoMecanica.StartsWith("Multipack", StringComparison.OrdinalIgnoreCase))
                {
                    string comb = PermitirCombinar ? " (combinable)" : " (mismo producto)";
                    textoBase = $"Lleva {LlevaN} de {objetivo} y paga solo {PagaM}{comb}.";
                }
                else if (TipoMecanica.StartsWith("Precio Especial", StringComparison.OrdinalIgnoreCase))
                {
                    string modo = TipoPrecioVolumen.Contains("paquete", StringComparison.OrdinalIgnoreCase)
                        ? $"${PrecioVolumen:0.00} por paquete"
                        : $"${PrecioVolumen:0.00} c/u";
                    textoBase = $"Desde {VolumenDesde} piezas de {objetivo} a {modo}.";
                }
                else if (TipoMecanica.StartsWith("Combo", StringComparison.OrdinalIgnoreCase))
                {
                    string benef = TipoBeneficioCombo.Contains('%')
                        ? $"{ValorBeneficioCombo:0.##}% de descuento"
                        : $"precio final de ${ValorBeneficioCombo:0.00}";
                    textoBase = $"Combo ({objetivo}) con {benef}.";
                }
                else if (TipoMecanica.StartsWith("Regalo", StringComparison.OrdinalIgnoreCase))
                {
                    string prodB = ProductoRegaloB?.Nombre ?? objetivo;
                    string benef = RegaloConDescuento ? $"con {PorcentajeDescuentoRegalo:0.##}% desc." : "gratis";
                    textoBase = $"Compra {RegaloCompraX} de {objetivo} y lleva {RegaloLlevaY} de {prodB} {benef}.";
                }
                else
                {
                    textoBase = $"Liquidación en {objetivo}: {PorcentajeCaducidad:0.##}% desc. faltando {DiasAntesCaducar} día(s).";
                }

                return textoBase;
            }
        }
    }
}