// Cómo sale una versión hecha con el diseñador, con los datos inventados de su fuente.
(function () {
  'use strict';

  const R = window.EG360Reportes;
  const datos = R.leerDatos('datos-del-disenador');
  const guia = document.getElementById('con-guia');
  const mostrar = R.visor(document.getElementById('vista'));
  const refrescar = () => mostrar(async () => {
    if (!window.PDFME) throw new Error('Revisa tu conexión y vuelve a cargar la página.');
    return R.generar(datos, datos.plantilla, R.ejemplo(datos), guia.checked);
  });
  guia.addEventListener('change', refrescar);
  refrescar();
})();
