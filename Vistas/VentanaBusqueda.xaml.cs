using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaBusqueda : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private List<ItemBusquedaProducto> _todosLosProductos = new();
        private string _categoriaFiltro = "TODOS";
        private AdornerLayer? _adornerLayerOwner;
        private CapaOpacaModalAdorner? _adornerOpaco;

        public Producto? ProductoSeleccionado { get; private set; }
        public decimal CantidadSeleccionada { get; private set; } = 1m;
        public event Action<Producto, decimal>? ProductoAgregado;

        public VentanaBusqueda()
        {
            InitializeComponent();
            AjustarTamanoProporcional();
            CargarCatalogoInicial();
            AplicarFiltros();

            Loaded += (_, _) =>
            {
                AjustarTamanoProporcional();
                AplicarFondoOpacoOwner();
                TxtBuscar.Focus();
            };

            Closed += (_, _) => QuitarFondoOpacoOwner();
        }

        /// <summary>
        /// Configura la ventana flotante al 85% del ancho y alto de la pantalla para evitar recortes.
        /// </summary>
        private void AjustarTamanoProporcional()
        {
            var areaTrabajo = SystemParameters.WorkArea;
            double anchoBase = (Owner != null && Owner.ActualWidth > 0) ? Owner.ActualWidth : areaTrabajo.Width;
            double altoBase = (Owner != null && Owner.ActualHeight > 0) ? Owner.ActualHeight : areaTrabajo.Height;

            Width = Math.Max(960, Math.Round(anchoBase * 0.85));
            Height = Math.Max(560, Math.Round(altoBase * 0.82));
        }

        /// <summary>
        /// Oscurece suavemente la ventana principal (MainWindow) mientras el buscador está abierto.
        /// </summary>
        private void AplicarFondoOpacoOwner()
        {
            if (Owner?.Content is UIElement contenidoOwner)
            {
                _adornerLayerOwner = AdornerLayer.GetAdornerLayer(contenidoOwner);
                if (_adornerLayerOwner != null)
                {
                    _adornerOpaco = new CapaOpacaModalAdorner(contenidoOwner);
                    _adornerLayerOwner.Add(_adornerOpaco);
                }
            }
        }

        private void QuitarFondoOpacoOwner()
        {
            if (_adornerLayerOwner != null && _adornerOpaco != null)
            {
                _adornerLayerOwner.Remove(_adornerOpaco);
                _adornerOpaco = null;
                _adornerLayerOwner = null;
            }
        }

        private void CargarCatalogoInicial()
        {
            var lista = _repoProductos.Buscar("") ?? new List<Producto>();
            _todosLosProductos = lista
                .Select(p => new ItemBusquedaProducto(p))
                .Where(p => p.Activo && p.StockActual > 0m) // Oculta inactivos y productos sin stock (StockActual <= 0)
                .ToList();
        }

        private void AplicarFiltros()
        {
            if (!IsLoaded || GridProductos == null) return;

            string q = (TxtBuscar?.Text ?? string.Empty).Trim().ToLowerInvariant();

            var filtrados = _todosLosProductos.Where(p =>
            {
                if (p.StockActual <= 0m) return false;

                bool coincideTexto = string.IsNullOrEmpty(q)
                    || (p.CodigoBarras?.ToLowerInvariant().Contains(q) ?? false)
                    || (p.Nombre?.ToLowerInvariant().Contains(q) ?? false)
                    || p.Categoria.ToLowerInvariant().Contains(q)
                    || p.UnidadDisplay.ToLowerInvariant().Contains(q);

                bool coincideCategoria = _categoriaFiltro switch
                {
                    "TODOS" => true,
                    "GRANEL" => p.EsGranel,
                    _ => p.Categoria.Contains(_categoriaFiltro, StringComparison.OrdinalIgnoreCase)
                };

                return coincideTexto && coincideCategoria;
            }).ToList();

            GridProductos.ItemsSource = filtrados;
            TxtContadorResultados.Text = filtrados.Count == 1
                ? "1 producto disponible"
                : $"{filtrados.Count} productos disponibles";

            if (filtrados.Count > 0)
            {
                GridProductos.SelectedIndex = 0;
                GridProductos.ScrollIntoView(filtrados[0]);
            }
        }

        // =========================================================================
        // EVENTOS DE BÚSQUEDA Y SELECCIÓN
        // =========================================================================
        private void TxtBuscar_TextChanged(object sender, TextChangedEventArgs e)
        {
            OcultarAviso();
            AplicarFiltros();
        }

        private void ChipCategoria_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                _categoriaFiltro = tag;
                AplicarFiltros();
                TxtBuscar?.Focus();
            }
        }

        private void GridProductos_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridProductos.SelectedItem is ItemBusquedaProducto item)
            {
                TxtUnidadCantidad.Text = item.UnidadDisplay;

                if (item.EsGranel)
                {
                    bool esGramos = string.Equals(item.UnidadNormalizada, "g", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(item.UnidadNormalizada, "gr", StringComparison.OrdinalIgnoreCase);
                    TxtEtiquetaCantidad.Text = esGramos ? "Peso (g):" : "Peso (kg):";
                    TxtCantidad.Text = esGramos ? "250" : "0.5";
                }
                else
                {
                    TxtEtiquetaCantidad.Text = "Cantidad:";
                    TxtCantidad.Text = "1";
                }
            }
        }

        // =========================================================================
        // NAVEGACIÓN CON TECLADO
        // =========================================================================
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BtnCancelar_Click(sender, e);
            }
            else if (e.Key == Key.F4)
            {
                e.Handled = true;
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                AgregarYSeguir();
            }
        }

        private void TxtBuscar_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                MoverSeleccionTabla(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                MoverSeleccionTabla(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    AgregarYSeguir();
                else
                    ConfirmarSeleccion();
            }
        }

        private void GridProductos_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    AgregarYSeguir();
                else
                    ConfirmarSeleccion();
            }
        }

        private void TxtCantidad_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    AgregarYSeguir();
                else
                    ConfirmarSeleccion();
            }
        }

        private void MoverSeleccionTabla(int delta)
        {
            int total = GridProductos.Items.Count;
            if (total == 0) return;

            int actual = GridProductos.SelectedIndex;
            int nuevo = actual < 0 ? 0 : Math.Clamp(actual + delta, 0, total - 1);

            GridProductos.SelectedIndex = nuevo;
            GridProductos.ScrollIntoView(GridProductos.SelectedItem);
        }

        private void GridProductos_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ConfirmarSeleccion();
        private void BtnSeleccionar_Click(object sender, RoutedEventArgs e) => ConfirmarSeleccion();
        private void BtnAgregarYSeguir_Click(object sender, RoutedEventArgs e) => AgregarYSeguir();

        private void BtnCancelar_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        // =========================================================================
        // VALIDACIÓN Y CONFIRMACIÓN (INCLUYE VALIDACIÓN DE PESO A GRANEL Y STOCK)
        // =========================================================================
        private bool IntentarObtenerSeleccionValida(out ItemBusquedaProducto item, out decimal cantidad)
        {
            item = null!;
            cantidad = 1m;

            if (GridProductos.SelectedItem is not ItemBusquedaProducto seleccionado)
            {
                MostrarAviso("Selecciona un producto de la lista.", esError: true);
                TxtBuscar.Focus();
                return false;
            }

            if (seleccionado.StockActual <= 0m)
            {
                MostrarAviso($"Sin existencia disponible: '{seleccionado.Nombre}' ya no cuenta con stock.", esError: true);
                AplicarFiltros();
                return false;
            }

            string limpio = (TxtCantidad.Text ?? string.Empty).Trim().Replace(',', '.');
            if (!decimal.TryParse(limpio, NumberStyles.Any, CultureInfo.InvariantCulture, out cantidad) || cantidad <= 0m)
            {
                MostrarAviso("Ingresa una cantidad o peso válido mayor a cero.", esError: true);
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
                return false;
            }

            if (!seleccionado.EsGranel && cantidad % 1m != 0m)
            {
                MostrarAviso($"'{seleccionado.Nombre}' se vende por pieza entera ({seleccionado.UnidadDisplay}).", esError: true);
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
                return false;
            }

            if (cantidad > seleccionado.StockActual)
            {
                MostrarAviso($"Stock insuficiente: solicitas {cantidad:0.###} {seleccionado.UnidadDisplay} y solo hay {seleccionado.StockTexto} disponibles.", esError: true);
                TxtCantidad.Focus();
                TxtCantidad.SelectAll();
                return false;
            }

            item = seleccionado;
            return true;
        }

        private void AgregarYSeguir()
        {
            if (!IntentarObtenerSeleccionValida(out var item, out decimal cantidad))
                return;

            ProductoSeleccionado = item.Entidad;
            CantidadSeleccionada = cantidad;
            ProductoAgregado?.Invoke(item.Entidad, cantidad);

            string cantTexto = item.EsGranel
                ? cantidad.ToString("0.###", CultureInfo.InvariantCulture)
                : cantidad.ToString("0", CultureInfo.InvariantCulture);

            MostrarAviso($"✓ Agregado a caja: {cantTexto} {item.UnidadDisplay} de {item.Nombre}", esError: false);

            TxtBuscar.Focus();
            TxtBuscar.SelectAll();
        }

        private void ConfirmarSeleccion()
        {
            if (!IntentarObtenerSeleccionValida(out var item, out decimal cantidad))
                return;

            ProductoSeleccionado = item.Entidad;
            CantidadSeleccionada = cantidad;
            ProductoAgregado?.Invoke(item.Entidad, cantidad);

            DialogResult = true;
            Close();
        }

        private void MostrarAviso(string mensaje, bool esError)
        {
            TxtAviso.Text = mensaje;
            if (esError)
            {
                BorderAviso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FAD9D9"));
                BorderAviso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D98B8B"));
                TxtAviso.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9E2F2F"));
            }
            else
            {
                BorderAviso.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C9DBD0"));
                BorderAviso.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166D3B"));
                TxtAviso.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"));
            }
            BorderAviso.Visibility = Visibility.Visible;
        }

        private void OcultarAviso() => BorderAviso.Visibility = Visibility.Collapsed;

        // =========================================================================
        // CAPA SEMITRANSPARENTE SOBRE MAINWINDOW MIENTRAS EL MODAL ESTÁ ABIERTO
        // =========================================================================
        private sealed class CapaOpacaModalAdorner : Adorner
        {
            private static readonly Brush FondoOpaco = new SolidColorBrush(Color.FromArgb(120, 7, 24, 33));

            public CapaOpacaModalAdorner(UIElement adornedElement) : base(adornedElement)
            {
                IsHitTestVisible = false;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                drawingContext.DrawRectangle(FondoOpaco, null, new Rect(new Point(0, 0), AdornedElement.RenderSize));
            }
        }

        // =========================================================================
        // MODELO DE PRESENTACIÓN CON IDENTIDAD VISUAL POR CATEGORÍA Y GRANEL
        // =========================================================================
        private sealed class ItemBusquedaProducto
        {
            public Producto Entidad { get; }

            public ItemBusquedaProducto(Producto entidad)
            {
                Entidad = entidad;

                string? catProp = LeerPropiedad<string>(entidad, "Categoria");
                Categoria = !string.IsNullOrWhiteSpace(catProp)
                    ? catProp.Trim()
                    : (entidad.EsGranel ? "A granel" : "Abarrotes");

                Activo = LeerPropiedad<bool?>(entidad, "Activo") ?? true;

                string rawUnidad = (entidad.UnidadMedida ?? string.Empty).Trim();
                UnidadNormalizada = rawUnidad.ToLowerInvariant() switch
                {
                    "kg" or "kilo" or "kilogramo" or "kilogramos" => "kg",
                    "g" or "gr" or "gramo" or "gramos" => "g",
                    _ => entidad.EsGranel ? "kg" : (string.IsNullOrWhiteSpace(rawUnidad) ? "PZA" : rawUnidad.ToUpperInvariant())
                };

                if (entidad.EsGranel)
                {
                    UnidadDisplay = UnidadNormalizada == "g" ? "Granel (g)" : "Granel (kg)";
                    UnidadTextoColor = CrearBrush("#B45309");
                }
                else
                {
                    UnidadDisplay = UnidadNormalizada;
                    UnidadTextoColor = CrearBrush("#143628");
                }

                ConfigurarIdentidadCategoria(Categoria);

                bool promoFlag = (LeerPropiedad<bool?>(entidad, "TienePromocion") ?? false)
                                 || (LeerPropiedad<bool?>(entidad, "EnPromocion") ?? false);
                decimal? precioPromo = LeerPropiedad<decimal?>(entidad, "PrecioPromocion");
                TienePromo = promoFlag || (precioPromo.HasValue && precioPromo.Value > 0 && precioPromo.Value < entidad.PrecioVenta);
                TextoPromo = precioPromo.HasValue && precioPromo.Value > 0 && precioPromo.Value < entidad.PrecioVenta
                    ? $"Promo {precioPromo.Value:C2}"
                    : "Promo";

                int? envaseId = LeerPropiedad<int?>(entidad, "EnvaseRetornableId");
                decimal? depositoDirecto = LeerPropiedad<decimal?>(entidad, "PrecioEnvase");
                var envaseCatalogo = CatalogoEnvasesService.ObtenerPorId(envaseId);

                if (envaseCatalogo != null)
                {
                    TieneEnvase = true;
                    TextoEnvase = $"+ Envase ({envaseCatalogo.PrecioDeposito:C2})";
                }
                else if (depositoDirecto.HasValue && depositoDirecto.Value > 0)
                {
                    TieneEnvase = true;
                    TextoEnvase = $"+ Envase ({depositoDirecto.Value:C2})";
                }
            }

            public string CodigoBarras => Entidad.CodigoBarras;
            public string Nombre => Entidad.Nombre;
            public string Categoria { get; }
            public string UnidadNormalizada { get; }
            public string UnidadDisplay { get; }
            public Brush UnidadTextoColor { get; }

            public decimal StockActual => Entidad.StockActual;
            public decimal PrecioVenta => Entidad.PrecioVenta;
            public bool EsGranel => Entidad.EsGranel;
            public bool Activo { get; }

            public string StockTexto => EsGranel
                ? $"{StockActual.ToString("0.###", CultureInfo.InvariantCulture)} {UnidadNormalizada}"
                : StockActual.ToString("0.##", CultureInfo.InvariantCulture);

            public Brush CategoriaTextoColor { get; private set; } = Brushes.Black;
            public Brush CategoriaIconoFill { get; private set; } = Brushes.Transparent;
            public Geometry CategoriaIconoData { get; private set; } = Geometry.Empty;

            public bool TienePromo { get; }
            public string TextoPromo { get; }
            public Visibility VisibilidadPromo => TienePromo ? Visibility.Visible : Visibility.Collapsed;

            public bool TieneEnvase { get; }
            public string TextoEnvase { get; } = string.Empty;
            public Visibility VisibilidadEnvase => TieneEnvase ? Visibility.Visible : Visibility.Collapsed;

            private void ConfigurarIdentidadCategoria(string cat)
            {
                string c = cat.ToLowerInvariant();

                if (c.Contains("lácteo") || c.Contains("lacteo"))
                {
                    CategoriaTextoColor = CrearBrush("#0369A1");
                    CategoriaIconoFill = CrearBrush("#BAE6FD");
                    CategoriaIconoData = Geometry.Parse("M 5,1 L 9,1 L 9,3 L 11,5 L 11,13 L 3,13 L 3,5 L 5,3 Z");
                }
                else if (c.Contains("bebida") || c.Contains("refresco") || c.Contains("jugo"))
                {
                    CategoriaTextoColor = CrearBrush("#0F766E");
                    CategoriaIconoFill = CrearBrush("#99F6E4");
                    CategoriaIconoData = Geometry.Parse("M 3,4 L 11,4 L 10,13 L 4,13 Z M 7,4 L 9,1");
                }
                else if (c.Contains("fruta") || c.Contains("verdura") || c.Contains("granel"))
                {
                    CategoriaTextoColor = CrearBrush("#15803D");
                    CategoriaIconoFill = CrearBrush("#BBF7D0");
                    CategoriaIconoData = Geometry.Parse("M 7,2 C 11,2 13,5 12,9 C 11,12 7,13 4,11 C 2,9 3,4 7,2 Z");
                }
                else if (c.Contains("panader") || c.Contains("pan") || c.Contains("botana"))
                {
                    CategoriaTextoColor = CrearBrush("#B45309");
                    CategoriaIconoFill = CrearBrush("#FDE68A");
                    CategoriaIconoData = Geometry.Parse("M 2,8 C 2,4 12,4 12,8 L 12,11 L 2,11 Z");
                }
                else if (c.Contains("carne") || c.Contains("embutido") || c.Contains("salchich"))
                {
                    CategoriaTextoColor = CrearBrush("#BE123C");
                    CategoriaIconoFill = CrearBrush("#FECDD3");
                    CategoriaIconoData = Geometry.Parse("M 3,4 C 6,2 11,3 12,7 C 12,11 7,12 4,10 C 2,8 2,5 3,4 Z");
                }
                else if (c.Contains("limpieza") || c.Contains("higiene"))
                {
                    CategoriaTextoColor = CrearBrush("#7E22CE");
                    CategoriaIconoFill = CrearBrush("#E9D5FF");
                    CategoriaIconoData = Geometry.Parse("M 7,1 L 8.5,5.5 L 13,7 L 8.5,8.5 L 7,13 L 5.5,8.5 L 1,7 L 5.5,5.5 Z");
                }
                else
                {
                    CategoriaTextoColor = CrearBrush("#1D5B79");
                    CategoriaIconoFill = CrearBrush("#D5E2F0");
                    CategoriaIconoData = Geometry.Parse("M 2,4 L 7,2 L 12,4 L 12,11 L 7,13 L 2,11 Z M 2,4 L 7,6 L 12,4 M 7,6 L 7,13");
                }
            }

            private static SolidColorBrush CrearBrush(string hex)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            }

            private static T? LeerPropiedad<T>(object obj, string propName)
            {
                var prop = obj.GetType().GetProperty(propName);
                if (prop == null) return default;
                var val = prop.GetValue(obj);
                return val is T typed ? typed : default;
            }
        }
    }
}