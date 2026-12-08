using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace MiPOS.Datos
{
    public static class ConexionBD
    {
        private static readonly string CarpetaDatos = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MiPOS");

        public static readonly string RutaBD = Path.Combine(CarpetaDatos, "pos.db");

        public static SqliteConnection ObtenerConexion()
        {
            if (!Directory.Exists(CarpetaDatos))
                Directory.CreateDirectory(CarpetaDatos);

            var conexion = new SqliteConnection($"Data Source={RutaBD}");
            conexion.Open();

            using var pragma = conexion.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();

            return conexion;
        }

        public static void InicializarBaseDeDatos()
        {
            using var conexion = ObtenerConexion();
            using var comando = conexion.CreateCommand();

            comando.CommandText = @"
                CREATE TABLE IF NOT EXISTS Usuarios (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Nombre TEXT NOT NULL,
                    Usuario TEXT NOT NULL UNIQUE,
                    PasswordHash TEXT NOT NULL,
                    PinHash TEXT,
                    Rol TEXT NOT NULL CHECK (Rol IN ('Cajero', 'Supervisor', 'Administrador')),
                    TemaOscuro INTEGER NOT NULL DEFAULT 0,
                    IntentosFallidos INTEGER NOT NULL DEFAULT 0,
                    Bloqueado INTEGER NOT NULL DEFAULT 0,
                    Activo INTEGER NOT NULL DEFAULT 1,
                    FechaCreacion TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Folios (
                    Tipo TEXT PRIMARY KEY,
                    UltimoNumero INTEGER NOT NULL DEFAULT 0
                );

                INSERT OR IGNORE INTO Folios (Tipo, UltimoNumero) VALUES ('VTA', 0);
                INSERT OR IGNORE INTO Folios (Tipo, UltimoNumero) VALUES ('MRM', 0);
                INSERT OR IGNORE INTO Folios (Tipo, UltimoNumero) VALUES ('PAG', 0);
                INSERT OR IGNORE INTO Folios (Tipo, UltimoNumero) VALUES ('ING', 0);

                CREATE TABLE IF NOT EXISTS BitacoraAnulaciones (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    TipoOperacion TEXT NOT NULL,
                    FolioAfectado TEXT NOT NULL,
                    Motivo TEXT NOT NULL,
                    UsuarioId INTEGER NOT NULL,
                    SupervisorId INTEGER,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id),
                    FOREIGN KEY (SupervisorId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS Configuracion (
                    Clave TEXT PRIMARY KEY,
                    Valor TEXT NOT NULL
                );

                    CREATE TABLE IF NOT EXISTS Productos (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    CodigoBarras TEXT NOT NULL UNIQUE,
                    Nombre TEXT NOT NULL,
                    EsGranel INTEGER NOT NULL DEFAULT 0,
                    UnidadMedida TEXT NOT NULL DEFAULT 'PZA',
                    PrecioVenta REAL NOT NULL DEFAULT 0,
                    CostoPromedio REAL NOT NULL DEFAULT 0,
                    StockActual REAL NOT NULL DEFAULT 0,
                    StockMinimo REAL NOT NULL DEFAULT 0,
                    ControlaCaducidad INTEGER NOT NULL DEFAULT 0,
                    Activo INTEGER NOT NULL DEFAULT 1,
                    FechaCreacion TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS LotesProducto (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProductoId INTEGER NOT NULL,
                    CodigoLote TEXT NOT NULL,
                    FechaCaducidad TEXT NOT NULL,
                    CantidadDisponible REAL NOT NULL DEFAULT 0,
                    CostoUnitario REAL NOT NULL DEFAULT 0,
                    FechaIngreso TEXT NOT NULL,
                    FOREIGN KEY (ProductoId) REFERENCES Productos(Id)
                );

                CREATE TABLE IF NOT EXISTS IngresosMercancia (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Folio TEXT NOT NULL UNIQUE,
                    ReferenciaDocumento TEXT,
                    ProveedorNombre TEXT,
                    TotalCosto REAL NOT NULL DEFAULT 0,
                    UsuarioId INTEGER NOT NULL,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS DetalleIngresoMercancia (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    IngresoId INTEGER NOT NULL,
                    ProductoId INTEGER NOT NULL,
                    CodigoLote TEXT,
                    FechaCaducidad TEXT,
                    Cantidad REAL NOT NULL,
                    CostoUnitario REAL NOT NULL,
                    Subtotal REAL NOT NULL,
                    FOREIGN KEY (IngresoId) REFERENCES IngresosMercancia(Id),
                    FOREIGN KEY (ProductoId) REFERENCES Productos(Id)
                );

                CREATE TABLE IF NOT EXISTS Mermas (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Folio TEXT NOT NULL UNIQUE,
                    ProductoId INTEGER NOT NULL,
                    LoteId INTEGER,
                    Cantidad REAL NOT NULL,
                    CostoUnitario REAL NOT NULL,
                    MontoPerdida REAL NOT NULL,
                    Motivo TEXT NOT NULL,
                    RequiereReposicionProveedor INTEGER NOT NULL DEFAULT 0,
                    UsuarioId INTEGER NOT NULL,
                    SupervisorId INTEGER,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (ProductoId) REFERENCES Productos(Id),
                    FOREIGN KEY (LoteId) REFERENCES LotesProducto(Id),
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id),
                    FOREIGN KEY (SupervisorId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS CortesCaja (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    UsuarioId INTEGER NOT NULL,
                    FechaApertura TEXT NOT NULL,
                    MontoInicial REAL NOT NULL DEFAULT 0,
                    FechaCierre TEXT,
                    EfectivoContado REAL,
                    TarjetaContado REAL,
                    TransferenciaContado REAL,
                    TotalEsperadoEfectivo REAL,
                    DiferenciaEfectivo REAL,
                    Estado TEXT NOT NULL DEFAULT 'Abierto' CHECK (Estado IN ('Abierto', 'Cerrado')),
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS Ventas (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Folio TEXT NOT NULL UNIQUE,
                    CorteId INTEGER,
                    UsuarioId INTEGER NOT NULL,
                    Subtotal REAL NOT NULL DEFAULT 0,
                    Descuento REAL NOT NULL DEFAULT 0,
                    Total REAL NOT NULL DEFAULT 0,
                    Cambio REAL NOT NULL DEFAULT 0,
                    Estado TEXT NOT NULL DEFAULT 'Completada' CHECK (Estado IN ('Completada', 'Cancelada')),
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (CorteId) REFERENCES CortesCaja(Id),
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS DetalleVenta (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    VentaId INTEGER NOT NULL,
                    ProductoId INTEGER NOT NULL,
                    CodigoBarras TEXT NOT NULL,
                    NombreProducto TEXT NOT NULL,
                    Cantidad REAL NOT NULL,
                    PrecioUnitario REAL NOT NULL,
                    CostoUnitario REAL NOT NULL,
                    Subtotal REAL NOT NULL,
                    FOREIGN KEY (VentaId) REFERENCES Ventas(Id),
                    FOREIGN KEY (ProductoId) REFERENCES Productos(Id)
                );

                CREATE TABLE IF NOT EXISTS PagosVenta (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    VentaId INTEGER NOT NULL,
                    MetodoPago TEXT NOT NULL CHECK (MetodoPago IN ('Efectivo', 'Tarjeta', 'Transferencia', 'Credito')),
                    Monto REAL NOT NULL,
                    Referencia TEXT,
                    FOREIGN KEY (VentaId) REFERENCES Ventas(Id)
                );

                CREATE TABLE IF NOT EXISTS Proveedores (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Nombre TEXT NOT NULL,
                    Empresa TEXT NOT NULL,
                    Telefono TEXT,
                    SaldoPendiente REAL NOT NULL DEFAULT 0,
                    Activo INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS ComprasProveedor (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProveedorId INTEGER NOT NULL,
                    FolioCompra TEXT NOT NULL,
                    MontoTotal REAL NOT NULL,
                    SaldoRestante REAL NOT NULL,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (ProveedorId) REFERENCES Proveedores(Id)
                );

                CREATE TABLE IF NOT EXISTS AbonosProveedor (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Folio TEXT NOT NULL UNIQUE,
                    ProveedorId INTEGER NOT NULL,
                    Monto REAL NOT NULL,
                    MetodoPago TEXT NOT NULL DEFAULT 'Efectivo',
                    UsuarioId INTEGER NOT NULL,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (ProveedorId) REFERENCES Proveedores(Id),
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS Clientes (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Nombre TEXT NOT NULL,
                    Telefono TEXT,
                    LimiteCredito REAL NOT NULL DEFAULT 0,
                    SaldoActual REAL NOT NULL DEFAULT 0,
                    Activo INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS MovimientosCliente (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ClienteId INTEGER NOT NULL,
                    TipoMovimiento TEXT NOT NULL CHECK (TipoMovimiento IN ('Cargo', 'Abono')),
                    Monto REAL NOT NULL,
                    Referencia TEXT,
                    UsuarioId INTEGER NOT NULL,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (ClienteId) REFERENCES Clientes(Id),
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS EnvasesRetornables (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProductoId INTEGER NOT NULL UNIQUE,
                    DescripcionEnvase TEXT NOT NULL,
                    PrecioEnvase REAL NOT NULL DEFAULT 0,
                    StockEnvasesVacios REAL NOT NULL DEFAULT 0,
                    FOREIGN KEY (ProductoId) REFERENCES Productos(Id)
                );

                CREATE TABLE IF NOT EXISTS MovimientosEnvase (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProductoId INTEGER NOT NULL,
                    ClienteId INTEGER,
                    TipoMovimiento TEXT NOT NULL CHECK (TipoMovimiento IN ('Prestado', 'DevueltoFisico', 'CobradoPerdida')),
                    Cantidad REAL NOT NULL,
                    MontoCobrado REAL NOT NULL DEFAULT 0,
                    UsuarioId INTEGER NOT NULL,
                    FechaHora TEXT NOT NULL,
                    FOREIGN KEY (ProductoId) REFERENCES Productos(Id),
                    FOREIGN KEY (ClienteId) REFERENCES Clientes(Id),
                    FOREIGN KEY (UsuarioId) REFERENCES Usuarios(Id)
                );

                CREATE TABLE IF NOT EXISTS Promociones (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Nombre TEXT NOT NULL,
                    Tipo TEXT NOT NULL CHECK (Tipo IN ('DescuentoPorcentaje', 'Caducidad', 'Combo')),
                    Valor REAL NOT NULL DEFAULT 0,
                    Activa INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS ColaImpresion (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FolioReferencia TEXT NOT NULL,
                    EsCopia INTEGER NOT NULL DEFAULT 0,
                    ContenidoTicket TEXT NOT NULL,
                    Estado TEXT NOT NULL DEFAULT 'Pendiente' CHECK (Estado IN ('Pendiente', 'Impreso', 'Error')),
                    FechaCreacion TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Respaldos (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RutaArchivo TEXT NOT NULL,
                    FechaHora TEXT NOT NULL
                );
            ";

            

            comando.ExecuteNonQuery();
        }
    }
}