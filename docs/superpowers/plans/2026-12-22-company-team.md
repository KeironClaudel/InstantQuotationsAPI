# Usuarios y permisos

El propietario gestiona su equipo desde Configuración. Puede invitar por correo, revisar invitaciones pendientes, renovarlas o cancelarlas y cambiar el rol o estado de sus compañeros. La propiedad y la administración de plataforma quedan fuera de este flujo. Una cuenta corresponde a una empresa porque el inicio de sesión solo pide correo y contraseña.

## Plan de implementación y verificación

1. Probar el ciclo de invitación con PostgreSQL local, un servicio de correo simulado y los servicios actuales de tokens y contraseñas. Cubrir el aislamiento por empresa, la protección del propietario, el vencimiento, la reutilización y la revocación de sesiones.
2. Crear la migración de invitaciones privadas e impedir que el mismo correo identifique dos cuentas. Usar una transacción para consumir la invitación y crear la cuenta. Guardar únicamente el hash del token. Usar el origen de la URL configurada para recuperar contraseñas y un fragmento en el enlace.
3. Incorporar la API de equipo con acceso de propietario y comprobación de la cuenta activa. Validar el estado de sesión al recibir el JWT y revocar las sesiones al cambiar el acceso.
4. Incorporar en la PWA la lista de usuarios, la gestión de invitaciones y una pantalla pública de aceptación. Excluir estas acciones de la cola sin conexión. Traducir los textos y probar el flujo móvil con la API simulada.
5. Ejecutar las pruebas de .NET y PostgreSQL, la compilación, ESLint y la prueba de navegador. Verificar los permisos de base de datos en el entorno autorizado. No enviar invitaciones reales durante las pruebas.
