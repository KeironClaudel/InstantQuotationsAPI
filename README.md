# InstantQuotations API

Backend para la gestión de cotizaciones con autenticación segura, branding por empresa, generación de PDF, envío por correo y enlaces públicos temporales para compartir documentos.

## Overview

InstantQuotations API resuelve el flujo completo de una cotización dentro de una misma plataforma:

- onboarding de companias con configuracion inicial y usuario administrador
- autenticacion basada en JWT usando cookies seguras
- administracion de branding, logos y datos fiscales por empresa
- creación, consulta y actualización de cotizaciones
- listado paginado con estado, impuestos y datos del cliente
- generacion de PDF para descarga o envio por correo
- enlaces temporales para compartir cotizaciones de forma pública

## Features

- Autenticacion con `accessToken` y `refreshToken` en cookies `HttpOnly`
- Proteccion CSRF para operaciones autenticadas
- Rate limiting global y politicas estrictas para autenticacion
- Validacion de requests con FluentValidation
- Arquitectura por capas con separacion de responsabilidades
- Persistencia con PostgreSQL y Entity Framework Core
- Generacion de PDF con QuestPDF
- Envio de correos con Resend
- Almacenamiento de logos en Supabase Storage
- Proxy autenticado de logos desde el backend
- Swagger en ambiente de desarrollo
- CORS configurado para integracion local con frontend en `localhost:5173`
- Soporte para `UserSecrets` en desarrollo

## Tech Stack

- .NET 8
- ASP.NET Core Web API
- Entity Framework Core 8
- PostgreSQL
- MediatR
- FluentValidation
- JWT Bearer Authentication
- QuestPDF
- Resend Email API
- Swagger / Swashbuckle

## Architecture

La solucion sigue una estructura por capas:

- `InstantProforms.API`: capa HTTP, controladores, middleware, contratos y seguridad
- `InstantProforms.Application`: casos de uso, comandos, queries y validaciones
- `InstantProforms.Domain`: entidades y reglas centrales del dominio
- `InstantProforms.Infrastructure`: persistencia, JWT, email, PDF y almacenamiento en Supabase

```text
InstantProforms/
|- InstantProforms.API/
|- InstantProforms.Application/
|- InstantProforms.Domain/
|- InstantProforms.Infrastructure/
`- InstantQuotations.slnx
```

## Quick Start

### Prerrequisitos

- .NET 8 SDK
- PostgreSQL
- Supabase Storage para logos de empresa
- Cuenta de Resend
- Dominio o remitente verificado en Resend para salida real
- Clave maestra de 32 bytes en Base64 para cifrar secretos por empresa

### Configuracion

La API soporta configuracion desde `appsettings.json` y `UserSecrets`.

Para desarrollo local, se recomienda usar `UserSecrets` para credenciales y valores sensibles:

```bash
dotnet user-secrets init --project InstantProforms.API
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=InstantProformsDb;Username=postgres;Password=your-password" --project InstantProforms.API
dotnet user-secrets set "JwtSettings:SecretKey" "REPLACE_WITH_A_SECRET_KEY_OF_AT_LEAST_32_CHARACTERS" --project InstantProforms.API
dotnet user-secrets set "SecretProtectionSettings:MasterKey" "BASE64_ENCODED_32_BYTE_KEY" --project InstantProforms.API
dotnet user-secrets set "ResendSettings:BaseUrl" "https://api.resend.com/" --project InstantProforms.API
dotnet user-secrets set "SupabaseStorage:Url" "https://your-project-ref.supabase.co" --project InstantProforms.API
dotnet user-secrets set "SupabaseStorage:ServiceRoleKey" "your-service-role-key" --project InstantProforms.API
dotnet user-secrets set "SupabaseStorage:BucketName" "logos" --project InstantProforms.API
dotnet user-secrets set "SupabaseStorage:CompanyLogosFolder" "company-logos" --project InstantProforms.API
```

Ajusta como minimo:

- `ConnectionStrings:DefaultConnection`
- `JwtSettings`
- `SecretProtectionSettings:MasterKey`
- `ResendSettings:BaseUrl`
- `SupabaseStorage`
- `PasswordResetSettings`
- `ProformShareSettings`

Ejemplo base:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=InstantProformsDb;Username=postgres;Password=your-password"
  },
  "JwtSettings": {
    "Issuer": "InstantProforms",
    "Audience": "InstantProformsClient",
    "SecretKey": "REPLACE_WITH_A_SECRET_KEY_OF_AT_LEAST_32_CHARACTERS",
    "AccessTokenExpirationMinutes": 15,
    "RefreshTokenExpirationDays": 7
  }
}
```

Configuracion relevante adicional:

- `PasswordResetSettings:ResetUrl`
- `ProformShareSettings:PublicDownloadUrl`
- `SecretProtectionSettings:MasterKey`
- `ResendSettings:BaseUrl`
- `SupabaseStorage:Url`
- `SupabaseStorage:ServiceRoleKey`
- `SupabaseStorage:BucketName`
- `SupabaseStorage:CompanyLogosFolder`

### Correos con Resend

La API envia correos mediante `POST /emails` de Resend y mantiene intactos los flujos existentes de:

- recuperacion de contrasena
- envío de cotizaciones con PDF adjunto

La configuracion de Resend ahora es por empresa y se guarda cifrada dentro de `CompanySettings`. La API nunca devuelve el `ApiKey` al frontend; solo expone si ya existe una clave configurada.

Configuracion global minima:

- `SecretProtectionSettings:MasterKey`
- `ResendSettings:BaseUrl`

Configuracion por empresa en `PUT /api/company-settings`:

- `ResendApiKey`
- `ResendSenderEmail`
- `ResendSenderName`
- `ResendReplyToEmail`

Para pruebas rapidas puedes usar un remitente de sandbox como `onboarding@resend.dev`, pero para produccion cada empresa necesita un remitente o dominio valido dentro de su cuenta de Resend.

### Logos de empresa

Los logos se suben a Supabase Storage durante el registro de empresa y al reemplazarlos desde configuracion.

La API guarda en base de datos la ruta relativa del objeto, por ejemplo:

```text
company-logos/{companyId}/{fileName}.png
```

La ruta relativa no debe incluir el nombre del bucket. El bucket se configura por separado en `SupabaseStorage:BucketName`.

Aunque el archivo este en Supabase, el frontend no debe usar directamente una URL publica de Supabase. El endpoint `GET /api/company-settings` devuelve `logoUrl` apuntando al backend:

```text
/api/company-settings/logo?v={storedPath}
```

Luego `GET /api/company-settings/logo` lee el objeto desde Supabase usando `SupabaseStorage:ServiceRoleKey` y devuelve los bytes con el `Content-Type` correcto. Esto evita depender de que el bucket sea publico y mantiene el logo disponible aunque Supabase rechace `/storage/v1/object/public/...`.

### Ejecutar localmente

```bash
dotnet restore
dotnet ef database update --project InstantProforms.Infrastructure --startup-project InstantProforms.API
dotnet run --project InstantProforms.API
```

URLs locales configuradas:

- `http://localhost:5020`
- `https://localhost:7210`

Swagger en desarrollo:

- `https://localhost:7210/swagger`

Frontend local permitido por CORS:

- `http://localhost:5173`
- `https://localhost:5173`

## Main Endpoints

### Auth

- `POST /api/auth/register-company`
- `POST /api/auth/login`
- `POST /api/auth/refresh`
- `POST /api/auth/logout`
- `GET /api/auth/me`
- `POST /api/auth/forgot-password`
- `POST /api/auth/reset-password`

### Security

- `GET /api/security/csrf-token`

### Company Settings

- `GET /api/company-settings`
- `GET /api/company-settings/logo`
- `PUT /api/company-settings`
- `PUT /api/company-settings/logo`

### Quotations (compatible `/api/proforms`)

- `POST /api/proforms`
- `GET /api/proforms` admite `number` para buscar por número completo o por fragmento, sin distinguir mayúsculas y minúsculas. Por ejemplo, `GET /api/proforms?number=2026200`. La búsqueda se aplica antes de paginar y se puede combinar con `clientName`, `status`, `fromDate` y `toDate`.
- `GET /api/proforms/{id}` devuelve el detalle y la marca de versión `version`.
- `PUT /api/proforms/{id}` recibe `{ "version": "...", "quotation": { ... } }`. Reenvía la versión del detalle sin redondearla. En `quotation` envía el formulario completo de creación con nombre del cliente y moneda. Incluye el `id` de cada partida existente que se conserva. Las nuevas se envían sin `id`, las omitidas se eliminan y el orden de la lista define el orden del documento.
  - Permite editar `Draft`, `Rejected`, `Expired` y `Cancelled`. Guarda como `Draft`, conserva número, fecha de emisión y porcentaje de impuesto, y recalcula los totales. Los enlaces públicos activos reflejan la última versión guardada.
  - Responde `409` si la versión cambió o el estado es `Sent` o `Accepted`. En estos dos estados hay que cambiar primero el estado con `PATCH` y volver a consultar el detalle. Una cotización inexistente o de otra empresa devuelve `404` al intentar editarla.
- `PATCH /api/proforms/{id}/status`
- `GET /api/proforms/{id}/pdf`
- `POST /api/proforms/{id}/send-email`
- `POST /api/proforms/{id}/share-link`
- `GET /api/proforms/{id}/share-links`
- `DELETE /api/proforms/{id}/share-links/{shareTokenId}`

### Imágenes al final de la cotización

Cada sección empieza en una página nueva al final del PDF. El título y la descripción se repiten si continúa en otras páginas. Las fotografías se distribuyen según sus proporciones y el espacio restante, con 14 puntos de separación vertical. Cada plano ocupa una página A4 horizontal si es más ancho que alto y vertical en los demás casos. La orientación se calcula por imagen, incluso dentro de la misma sección. La base de datos guarda el orden, los textos y las referencias a los archivos privados. Quien tenga un enlace público activo podrá ver los anexos en el PDF actualizado.

- `GET /api/proforms/{id}` incluye `attachments`, `canAddAttachments` y `canManageAttachments`. La vista previa individual se obtiene con `GET /api/proforms/{id}/attachments/{attachmentId}` y requiere sesión de la misma empresa.
- `POST /api/proforms/with-attachments` y `PUT /api/proforms/{id}/with-attachments` reciben `multipart/form-data`. El campo `payload` contiene JSON con `quotation`, `attachments` y, para actualizar, la `version` del detalle. Cada entrada incluye `title` (1 a 150 caracteres), `description` opcional (hasta 1500), `id` si ya existe y `fileIndex` si hay una foto nueva o de reemplazo. El índice empieza en cero y corresponde a los campos binarios `files`.
- Agrupa imágenes consecutivas con un mismo `sectionId` (UUID por cotización), título, descripción y `keepOriginalResolution`. Si falta el identificador, cada imagen constituye su propia sección. Los planos usan `keepOriginalResolution: true`. Cambiar el modo requiere volver a enviar el archivo.
- Envía la lista completa en el orden del PDF. Cualquier miembro de la empresa puede añadir secciones al final de una cotización editable. Solo el creador puede reemplazar, modificar, eliminar o reordenar las anteriores. En cotizaciones antiguas sin creador, esa gestión corresponde al propietario de la empresa. El PUT convencional en JSON conserva todos los anexos.
- Se permiten hasta 10 secciones y 20 imágenes estáticas JPEG, PNG o WebP. El límite es de 10 MiB y 25 megapíxeles por archivo y 25 MiB de imágenes por cotización. La API reconstruye las fotografías como JPEG de hasta 1920 px y 500 000 bytes. Los planos se reconstruyen como PNG sin pérdida y conservan sus dimensiones. El límite de 10 MiB también se aplica al PNG resultante.

#### Preparación del entorno

1. Aplica las migraciones hasta `20261223002752_AddQuotationAttachmentSections` a la base de datos de destino con `dotnet ef database update --project InstantProforms.Infrastructure --startup-project InstantProforms.API`.
2. Crea un bucket **privado** en Supabase Storage llamado `quotation-attachments` (configurable con `SupabaseStorage__AttachmentsBucketName`), separado del bucket de logos. Configura `image/jpeg` e `image/png` como formatos permitidos, con un límite de 10 MiB por objeto. Reserva las operaciones de almacenamiento para la API con la clave de servicio del servidor. Revisa que las políticas existentes no permitan acceso directo a clientes.
3. Para activar el escaneo antivirus, configura `Attachments__ClamAvHost` y, si corresponde, `Attachments__ClamAvPort` (3310 por defecto) con un servicio ClamAV en una red privada de confianza. Si falta el host se omite el escaneo. Si está configurado y el servicio no responde, se rechaza la carga.

#### Usuarios y permisos

Desde **Configuración → Usuarios y permisos**, el propietario y los administradores pueden consultar los usuarios de su empresa, invitarlos, cambiar sus roles y desactivar o reactivar cuentas. Los roles asignables son `Admin` y `Employee`. El administrador puede editar la empresa y su logo. El empleado trabaja con cotizaciones y clientes. Solo el propietario de la empresa configura sus credenciales de correo. La administración de plataforma sigue siendo independiente.

**Instalación**. Después de las migraciones de EF, aplica una vez `supabase/migrations/company_team.sql` como propietario de la base de datos. Se requiere acceso interno al esquema privado `company_team`. La tabla de invitaciones usa RLS sin políticas de acceso para clientes. El índice único de correo normalizado coincide con el inicio de sesión por correo. Comprueba que no haya correos duplicados entre empresas antes de aplicar la migración a otro entorno.

La invitación utiliza Resend de la empresa y el origen de `PasswordResetSettings__ResetUrl`, que debe apuntar al frontend HTTPS (HTTP se admite en localhost). La ruta es `/accept-invitation`. El enlace vence en 48 horas, se almacena solo el hash del token y reenviar invalida el anterior. La cuenta se crea al aceptar. Cancelar cierra la invitación y desactivar conserva la cuenta y sus datos. Si falla el correo, revisa la configuración y las invitaciones pendientes antes de reenviar.

- `GET /api/company/team` devuelve los miembros y las invitaciones abiertas de la empresa autenticada.
- `POST /api/company/team/invitations` recibe `email` y `role`. Usa `POST /api/company/team/invitations/{id}/resend` para reenviar o `DELETE /api/company/team/invitations/{id}` para cancelar.
- `PATCH /api/company/team/members/{id}` acepta un único campo, `role` o `isActive`. Cambiarlo invalida las sesiones y los enlaces de recuperación pendientes. No permite modificar al propietario ni la cuenta propia. Al retirar el rol de administrador o desactivar la cuenta se invalidan sus invitaciones pendientes. El propietario u otro administrador pueden reenviarlas.
- `POST /api/public/team/accept` recibe `token`, `fullName` y `password`. El correo, el rol y la empresa se obtienen de la invitación. El usuario inicia sesión después.

La prueba `CompanyTeamTests` usa la misma base local desechable que las pruebas de adjuntos y simula el correo. No requiere credenciales de envío reales.

#### Revisión y reintentos de adjuntos

El propietario y los administradores activos pueden autorizar eliminaciones individuales de imágenes huérfanas mediante `POST /api/company/attachments/{id}/approve`. El campo `confirmId` debe coincidir con el identificador del caso. Se exige `Owner` o `Admin` en la sesión y se comprueban de nuevo el rol y la empresa en la base de datos al registrar la decisión. Solo se admiten casos de esa empresa en revisión desde hace al menos siete días. La autorización queda asociada al usuario y la eliminación se encola para la tarea diaria. Conservar, reabrir y ejecutar el escaneo global requieren administración de plataforma.

Todos los miembros activos pueden consultar los archivos huérfanos de su propia empresa desde **Menú de cuenta → Archivos huérfanos**. La API comprueba la pertenencia y el estado de la cuenta y de la empresa en cada petición. El listado `GET /api/company/attachments?page=1` y sus totales se limitan a esa empresa. Los casos bloqueados o sin empresa identificable quedan reservados para la revisión global.

`GET /api/company/attachments/{id}/preview` valida la empresa y la versión del objeto, reconstruye una vista previa JPEG y vuelve a verificar el caso antes de responder. No expone rutas de Storage. Los miembros tienen acceso de lectura incluso si no crearon la cotización. Los administradores pueden cambiar de la vista global a **Mi empresa** para abrir estas vistas previas.

El administrador de plataforma accede desde **Menú de cuenta → Archivos huérfanos**. La API aplica `PlatformAdminOnly` a `GET /api/admin/attachments?page=1`, `POST /api/admin/attachments/scan` y `POST /api/admin/attachments/{id}/decision`. Se muestran metadatos de todas las empresas, sin enlaces a los archivos. Cada decisión registra el usuario y la fecha. Se admite `keep`, `reopen` o `approve` en `action`. Para autorizar el borrado también se exige el mismo UUID en `confirmId`. Un 409 requiere volver a consultar el caso.

- Eliminar o reemplazar un adjunto registra la retirada en la transacción de la cotización. Tras confirmar la transacción, la API intenta eliminar el objeto de inmediato. Si queda en Storage se reintenta desde el séptimo día.
- Una subida con guardado incierto se conserva. El escaneo ignora objetos de menos de 15 minutos. Un archivo sin solicitud de borrado requiere siete días desde su detección y aprobación manual explícita. Conservar permite reabrir la revisión más adelante.
- El proceso valida el bucket privado, la ruta, el ID, la versión y las referencias, incluidos los logos. Los identificadores y rutas son de un solo uso. No sobrescribas objetos por fuera de la aplicación. La API de Storage elimina por ruta y no existe una transacción común con PostgreSQL.
- El catálogo se lee en PostgreSQL. La eliminación física se hace exclusivamente mediante la API de Storage. La tarea diaria procesa hasta 10 objetos y deja al menos 20 horas entre intentos. Si el proyecto se pausa, la cola permanece para la próxima ejecución disponible.

**Instalación en otro proyecto Supabase**

1. Después de EF, ejecuta como propietario los scripts de `supabase/migrations` en este orden, primero `attachment_review.sql` y después `schedule_attachment_retries.sql`. La conexión interna de la API debe tener acceso al esquema privado `attachment_ops`. Estos scripts y la función usan el nombre fijo `quotation-attachments` en el mismo proyecto que la base de datos.
2. Despliega `supabase/functions/attachment-retries` con verificación JWT activa. La función utiliza las variables integradas de Supabase y exige un ticket de un solo uso válido por tres minutos.
3. Inserta una fila en `attachment_ops.config(project_url, anon_key)` con el origen HTTPS del proyecto sin barra final y su JWT público `anon`. Actualiza la fila al rotarlo. Nunca introduzcas una clave de servicio en esa tabla.
4. Ejecuta `select attachment_ops.dispatch(true)`. Comprueba en `attachment_ops.runs` que la simulación acaba con `finished_at` y cero procesados. Consulta `net._http_response` por `request_id` si falla. La simulación comprueba el bucket sin eliminar archivos.
5. Ejecuta `activate_attachment_retries.sql` dentro de las siguientes 24 horas. Comprueba en `cron.job` el trabajo `quotation-attachment-review` a las 08:00 GMT. Solo invoca la función cuando hay trabajo pendiente. Para suspenderlo usa `select cron.unschedule('quotation-attachment-review')`. Los casos se conservan.

**Pruebas**. Ejecuta `node --test supabase/tests/worker.test.mjs` y `dotnet test`. En una base local vacía y desechable ejecuta `psql -v ON_ERROR_STOP=1 -f supabase/tests/attachment_review.sql`. Para incluir la prueba de EF con PostgreSQL configura `ATTACHMENT_TEST_LOCAL=1`, `PGPORT`, `PGUSER` y `PGPASSWORD` para la base `postgres` de localhost. Ambas pruebas SQL revierten sus cambios.

### Public Access

- `GET /api/public/proforms/download?token={token}`

## Security

- JWT Bearer con lectura del token desde cookie `accessToken`
- Refresh token en cookie `refreshToken`
- Logout idempotente via `POST /api/auth/logout` aunque no haya sesion autenticada activa
- Cookie/header CSRF:
  - cookie `XSRF-TOKEN`
  - header `X-CSRF-TOKEN`
- Politica global de autenticacion por defecto
- Rate limit por IP y politicas especiales para endpoints sensibles
- Limpieza automatica de cookie CSRF legacy de `/api/auth`

## Notes

- Swagger solo se habilita en `Development`
- La API crea automaticamente `wwwroot/uploads` si no existe
- Los logos se guardan en Supabase Storage y se sirven al frontend mediante `GET /api/company-settings/logo`
- Si un logo devuelve `400 Bucket not found` desde `/storage/v1/object/public/...`, revisar que el frontend este usando el `logoUrl` del backend y que Render tenga configurado el bucket correcto en `SupabaseStorage:BucketName`
- Los enlaces publicos dependen de `ProformShareSettings:PublicDownloadUrl`
- La recuperacion de contrasena depende de `PasswordResetSettings:ResetUrl`
- El frontend local permitido por defecto es `localhost:5173`

## Project Status

Proyecto funcional para:

- autenticacion y sesiones
- configuracion de empresa
- gestión de cotizaciones
- actualización manual del estado de cotizaciones
- descarga de PDF
- envio por correo
- enlaces publicos temporales

## License

Pendiente de definir.
