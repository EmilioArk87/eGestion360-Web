// Arma en el navegador el PDF de un registro y lo manda a imprimir (ADR-031, RP18). El servidor decidió antes si se puede imprimir.
(function () {
  'use strict';

  const R = window.EG360Reportes;
  const raiz = document.getElementById('visor-de-pdf');
  const marco = raiz.querySelector('[data-marco]');
  const aviso = raiz.querySelector('[data-aviso]');
  const guia = raiz.dataset.guia === 'si';
  const alCargar = raiz.dataset.imprimir === 'si';

  /** El cuadro de impresión del PDF. Si el navegador no lo permite, queda el botón de su visor. */
  function imprimir() {
    try {
      marco.contentWindow.focus();
      marco.contentWindow.print();
    } catch {
      aviso.textContent = 'Usa el botón de imprimir del visor, o «Abrir en otra pestaña», en «Tamaño real (100 %)».';
    }
  }

  if (alCargar) {
    marco.addEventListener('load', function alTenerElPdf() {
      if (!marco.src.startsWith('blob:')) return;
      marco.removeEventListener('load', alTenerElPdf);
      setTimeout(imprimir, 400);   // el visor de PDF termina de dibujar después del «load» del marco
    });
  }

  R.visor(raiz)(async () => {
    try {
      if (!window.PDFME) throw new Error('Revisa tu conexión y vuelve a cargar la página.');
      const datos = R.leerDatos('datos-de-impresion');
      const pdf = await R.generar(datos, datos.plantilla, datos.valores, guia);
      // Los botones que necesitan el PDF se activan solo cuando existe.
      for (const boton of document.querySelectorAll('[data-con-pdf]')) boton.disabled = false;
      return pdf;
    } catch (error) {
      for (const respaldo of document.querySelectorAll('[data-si-falla]')) respaldo.hidden = false;
      throw error;
    }
  });

  for (const boton of document.querySelectorAll('[data-imprimir-pdf]')) boton.addEventListener('click', imprimir);
})();
