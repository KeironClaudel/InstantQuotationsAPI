# Anexos de imágenes en cotizaciones

El PDF se genera en cada descarga, envío o consulta pública. Cada anexo ocupa una página A4 al final, con título, descripción e imagen. Los objetos privados están separados por empresa, usuario y cotización.

1. Permitir a todos los usuarios de la empresa consultar las imágenes y el PDF y añadir anexos en cotizaciones editables, incluidas las antiguas. Restringir los cambios sobre anexos ya guardados al creador o al propietario si falta el autor histórico. Probar el aislamiento de empresas, el rechazo de archivos falsos, los límites y la reconstrucción JPEG. Registrar creador y anexos en EF Core y generar una migración sin alterar los datos existentes.
2. Extender la creación y edición con una variante multipart. Conservar JSON para los clientes actuales. Validar antes de subir, guardar en un bucket privado y compensar errores. Comprobar permisos, versión y estado.
3. Integrar la descarga privada del JPEG y las páginas finales en QuestPDF, incluyendo correo y enlaces vigentes. Probar orden y número de páginas.
4. Añadir editor, vista previa y detalle web. Conservar imágenes de borrador cifradas en IndexedDB, sin enviar cotizaciones incompletas a la cola antigua. Comprobar recuperación y guardado en la PWA con Edge.
5. Ejecutar pruebas, compilación y lint. Documentar la preparación de Supabase, análisis antimalware y despliegue. No aplicar cambios en producción desde estas pruebas.
