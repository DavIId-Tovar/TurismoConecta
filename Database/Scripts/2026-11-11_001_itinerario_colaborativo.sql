/* ════════════════════════════════════════════════════════════════
   Itinerarios colaborativos en vivo (Módulo 8 del documento técnico:
   "actualización en vivo del estado del itinerario cuando se comparte
   con otro usuario").

   1) ItinerarioColaborador: personas invitadas a un itinerario.
        permiso   'Editor' (agrega, quita, reordena, cambia fechas y notas)
                  'Lector' (solo ve y exporta)
        idUsuario NULL = invitación PENDIENTE: el correo aún no tiene cuenta
                  (o no la ha confirmado). Al confirmar el correo, la API
                  llena idUsuario y fechaAceptacion.
   2) Itinerario.version: sube en cada guardado. Si dos personas editan a
      la vez, el segundo guardado trae una versión vieja y la API lo
      rechaza en vez de pisar los cambios del primero.

   Idempotente: se puede ejecutar varias veces sin error.
   ════════════════════════════════════════════════════════════════ */

SET XACT_ABORT ON;
-- Los índices filtrados (WHERE idUsuario ...) exigen estas dos opciones; sqlcmd las trae apagadas
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

-- ── 1. Versión del itinerario ──
IF COL_LENGTH(N'dbo.Itinerario', N'version') IS NULL
BEGIN
    ALTER TABLE dbo.Itinerario
        ADD version INT NOT NULL
            CONSTRAINT DF_Itinerario_version DEFAULT (1);
END;
GO

-- ── 2. Colaboradores e invitaciones ──
IF OBJECT_ID(N'dbo.ItinerarioColaborador', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ItinerarioColaborador
    (
        idItinerarioColaborador INT IDENTITY(1,1) NOT NULL,
        idItinerario            INT NOT NULL,
        idUsuario               INT NULL,             -- NULL = invitación pendiente
        emailInvitado           NVARCHAR(256) NOT NULL, -- siempre en minúsculas
        permiso                 NVARCHAR(10) NOT NULL,
        idUsuarioInvito         INT NOT NULL,
        fechaInvitacion         DATETIME2(0) NOT NULL
            CONSTRAINT DF_ItinerarioColaborador_fechaInvitacion DEFAULT (SYSDATETIME()),
        fechaAceptacion         DATETIME2(0) NULL,

        CONSTRAINT PK_ItinerarioColaborador PRIMARY KEY (idItinerarioColaborador),

        -- Al borrar el itinerario se van sus colaboradores
        CONSTRAINT FK_ItinerarioColaborador_Itinerario
            FOREIGN KEY (idItinerario) REFERENCES dbo.Itinerario (idItinerario) ON DELETE CASCADE,

        CONSTRAINT FK_ItinerarioColaborador_Usuario
            FOREIGN KEY (idUsuario) REFERENCES dbo.Usuario (idUsuario),

        CONSTRAINT FK_ItinerarioColaborador_UsuarioInvito
            FOREIGN KEY (idUsuarioInvito) REFERENCES dbo.Usuario (idUsuario),

        CONSTRAINT CK_ItinerarioColaborador_permiso
            CHECK (permiso IN (N'Editor', N'Lector')),

        -- Un mismo correo no puede estar dos veces en el mismo itinerario
        CONSTRAINT UQ_ItinerarioColaborador_Itinerario_Email
            UNIQUE (idItinerario, emailInvitado)
    );
END;
GO

-- "Compartidos conmigo": itinerarios donde participa un usuario
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_ItinerarioColaborador_Usuario'
                 AND object_id = OBJECT_ID(N'dbo.ItinerarioColaborador'))
BEGIN
    CREATE INDEX IX_ItinerarioColaborador_Usuario
        ON dbo.ItinerarioColaborador (idUsuario)
        INCLUDE (idItinerario, permiso)
        WHERE idUsuario IS NOT NULL;
END;
GO

-- Al confirmar un correo se buscan sus invitaciones pendientes
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_ItinerarioColaborador_Pendientes'
                 AND object_id = OBJECT_ID(N'dbo.ItinerarioColaborador'))
BEGIN
    CREATE INDEX IX_ItinerarioColaborador_Pendientes
        ON dbo.ItinerarioColaborador (emailInvitado)
        WHERE idUsuario IS NULL;
END;
GO

-- ── 3. Tipos de notificación nuevos ──
IF NOT EXISTS (SELECT 1 FROM dbo.TiposNotificacion WHERE codigo = N'ITINERARIO_INVITACION')
    INSERT INTO dbo.TiposNotificacion (codigo, descripcion)
    VALUES (N'ITINERARIO_INVITACION', N'Te invitaron a un itinerario');

IF NOT EXISTS (SELECT 1 FROM dbo.TiposNotificacion WHERE codigo = N'ITINERARIO_EDITADO')
    INSERT INTO dbo.TiposNotificacion (codigo, descripcion)
    VALUES (N'ITINERARIO_EDITADO', N'Cambios en un itinerario compartido');
GO

-- ── Registro del script (solo si todo quedó creado) ──
IF COL_LENGTH(N'dbo.Itinerario', N'version') IS NOT NULL
   AND OBJECT_ID(N'dbo.ItinerarioColaborador', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.HistorialScripts WHERE nombreScript = N'2026-11-11_001_itinerario_colaborativo')
    INSERT INTO dbo.HistorialScripts (nombreScript) VALUES (N'2026-11-11_001_itinerario_colaborativo');
GO

-- Verificación
SELECT COUNT(*) AS Colaboradores FROM dbo.ItinerarioColaborador;
SELECT TOP 5 idItinerario, nombre, version FROM dbo.Itinerario ORDER BY idItinerario;
SELECT codigo FROM dbo.TiposNotificacion WHERE codigo LIKE N'ITINERARIO%';
SELECT nombreScript, fechaEjecucion FROM dbo.HistorialScripts ORDER BY nombreScript;
