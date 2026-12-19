// El diseñador de reportes (ADR-031, Fase 2): pdfme con los campos de la fuente, la vista previa con datos inventados y el guardado del borrador.
(function () {
  'use strict';

  const $ = id => document.getElementById(id);
  const R = window.EG360Reportes;
  const raiz = $('disenador');
  const formulario = $('guardar');

  let datos;
  let disenador;
  let huella;
  let guardado;             // la plantilla tal como está en la base, para saber si hay cambios
  let ocupado = false;

  const actual = () => disenador.getTemplate();
  const hayCambios = () => disenador && JSON.stringify(actual()) !== guardado;

  // ── Avisos ────────────────────────────────────────────────────────────

  function avisar(clase, titulo, lineas = []) {
    const aviso = $('aviso');
    aviso.className = 'alert py-2 mb-2 ' + clase;
    aviso.replaceChildren(titulo);
    if (lineas.length) {
      const lista = document.createElement('ul');
      lista.className = 'mb-0';
      for (const linea of lineas) {
        const li = document.createElement('li');
        li.textContent = linea;
        lista.append(li);
      }
      aviso.append(lista);
    }
    aviso.hidden = false;
  }

  function pintarEstado() {
    const cambios = hayCambios();
    $('estado').textContent = cambios ? 'Cambios sin guardar' : 'Guardado';
    $('estado').className = 'badge ' + (cambios ? 'bg-warning text-dark' : 'bg-success');
  }

  // ── Servidor ──────────────────────────────────────────────────────────

  function direccion(accion) {
    const url = new URL(location.href);   // conserva el número del reporte
    url.searchParams.set('handler', accion);
    return url;
  }

  // La ficha contra falsificación es de la sesión con que se abrió la página. Si la persona volvió a entrar en otra pestaña, se toma la
  // nueva: así no pierde lo que diseñó.
  async function renovarFicha() {
    const respuesta = await fetch(location.href);
    if (respuesta.redirected || !respuesta.ok) return false;
    const pagina = new DOMParser().parseFromString(await respuesta.text(), 'text/html');
    const nueva = pagina.querySelector('#guardar [name=__RequestVerificationToken]');
    if (nueva) formulario.elements.__RequestVerificationToken.value = nueva.value;
    return !!nueva;
  }

  async function enviar(accion, plantilla) {
    const pedir = () => {
      const cuerpo = new FormData(formulario);
      cuerpo.set('contenido', plantilla);
      cuerpo.set('huella', huella);
      return fetch(direccion(accion), {
        method: 'POST', body: cuerpo, headers: { 'X-Requested-With': 'XMLHttpRequest', Accept: 'application/json' }
      });
    };
    let respuesta;
    let sinSesion = false;
    try {
      respuesta = await pedir();
      if (respuesta.status === 400) {
        sinSesion = !await renovarFicha();
        if (!sinSesion) respuesta = await pedir();
      }
    } catch {
      return { ok: false, errores: ['No hay conexión con el servidor. Tu diseño sigue en esta página: inténtalo de nuevo.'] };
    }
    if ((respuesta.headers.get('content-type') ?? '').includes('application/json') && respuesta.ok) return respuesta.json();
    return {
      ok: false,
      errores: [sinSesion || respuesta.redirected || respuesta.status === 403
        ? 'Tu sesión terminó o ya no tienes permiso para editar. Entra otra vez en otra pestaña y vuelve a guardar aquí: tu diseño sigue en esta página.'
        : `El servidor no aceptó el pedido (${respuesta.status}). Tu diseño sigue en esta página.`]
    };
  }

  // RP12: además de lo que revisa el servidor, el PDF tiene que poder armarse. Lo del servidor se explica mejor, así que va primero.
  async function revisar() {
    const r = await enviar('Validar', JSON.stringify(actual()));
    if (!r.ok) return r.errores;
    try {
      await R.generar(datos, actual(), R.ejemplo(datos), true);
      return [];
    } catch (error) {
      return ['El PDF no se pudo armar con los datos de ejemplo. ' + error.message];
    }
  }

  async function guardar() {
    const plantilla = JSON.stringify(actual());
    const fallas = await revisar();
    const r = fallas.length ? { ok: false, errores: fallas } : await enviar('Guardar', plantilla);
    if (!r.ok) {
      avisar('alert-danger', 'No se guardó:', r.errores);
      return false;
    }
    huella = r.huella;
    guardado = plantilla;
    pintarEstado();
    avisar('alert-success', `Borrador guardado a las ${r.hora}. Lo que se imprime no cambia hasta publicarlo.`);
    return true;
  }

  async function validar() {
    const fallas = await revisar();
    if (fallas.length) avisar('alert-danger', 'Falta corregir:', fallas);
    else avisar('alert-success', 'El diseño está bien y el PDF se arma con los datos de ejemplo.');
  }

  async function ocupar(trabajo) {
    if (ocupado) return;
    ocupado = true;
    raiz.querySelectorAll('[data-accion]').forEach(b => { b.disabled = true; });
    try { await trabajo(); } finally {
      ocupado = false;
      raiz.querySelectorAll('[data-accion]').forEach(b => { b.disabled = false; });
    }
  }

  // ── Diseñar ───────────────────────────────────────────────────────────

  // Lo que se arrastra desde la barra empieza fijo: solo los campos de la fuente se llenan con datos.
  function pluginsDelDisenador() {
    const propios = {
      Texto: { content: 'Texto' },
      'Texto con variables': { text: 'Escribe aquí y pon los campos entre llaves', readOnly: false },
      QR: { content: 'Texto o dirección del código' },
      Tabla: { head: ['Columna 1', 'Columna 2'], content: '[["",""],["",""]]', headWidthPercentages: [50, 50] },
    };
    return Object.fromEntries(Object.entries(window.PDFME.plugins).map(([nombre, plugin]) => [nombre, {
      ...plugin,
      propPanel: { ...plugin.propPanel, defaultSchema: { ...plugin.propPanel.defaultSchema, readOnly: true, ...propios[nombre] } }
    }]));
  }

  function cambiarPlantilla(plantilla) {
    disenador.updateTemplate(plantilla, { page: disenador.getPageCursor() });
    pintarEstado();
  }

  // Al escribir un campo entre llaves en la hoja, pdfme no siempre lo anota y ahí se ve en blanco: se anota con su dato de ejemplo.
  function anotarVariables() {
    const ejemplos = R.ejemplo(datos);
    const plantilla = structuredClone(actual());
    let cambio = false;
    for (const texto of plantilla.schemas.flat().filter(e => e.type === 'multiVariableText')) {
      const campos = R.variablesDe(texto.text);
      if (JSON.stringify(campos) === JSON.stringify(texto.variables)) continue;
      texto.variables = campos;
      texto.content = JSON.stringify(Object.fromEntries(campos.map(c => [c, ejemplos[c] ?? c])));
      texto.readOnly = campos.length === 0;
      cambio = true;
    }
    if (cambio) disenador.updateTemplate(plantilla, { page: disenador.getPageCursor() });
  }

  function ponerCampo(campo) {
    const plantilla = structuredClone(actual());
    if (!plantilla.schemas.flat().some(e => e.name === campo.nombre)) {
      const pagina = plantilla.schemas[disenador.getPageCursor()];
      const { width, height } = plantilla.basePdf;
      pagina.push({
        name: campo.nombre, type: 'text', content: campo.ejemplo, readOnly: false,
        position: { x: Math.min(20, width / 10), y: Math.min(20 + (pagina.length % 20) * 8, height - 8) },
        width: Math.min(70, width / 2), height: 7,
        fontSize: 12, alignment: 'left', verticalAlignment: 'top', lineHeight: 1, characterSpacing: 0, fontColor: '#000000'
      });
      cambiarPlantilla(plantilla);
    }
    disenador.selectSchemas({ name: campo.nombre });
  }

  function listaDeCampos() {
    const lista = $('campos');
    for (const campo of datos.campos) {
      const item = $('campo-modelo').content.firstElementChild.cloneNode(true);
      item.querySelector('[data-titulo]').textContent = campo.titulo;
      item.querySelector('[data-explicacion]').textContent = campo.explicacion;
      const poner = item.querySelector('[data-poner]');
      poner.setAttribute('aria-label', `Poner ${campo.titulo} en la hoja`);
      poner.addEventListener('click', () => ponerCampo(campo));
      const copiar = item.querySelector('[data-copiar]');
      const etiqueta = `{${campo.nombre}}`;
      copiar.textContent = etiqueta;
      copiar.setAttribute('aria-label', `Copiar ${etiqueta}`);
      copiar.addEventListener('click', async () => {
        try { await navigator.clipboard.writeText(etiqueta); } catch { return; }
        copiar.textContent = 'Copiado';
        setTimeout(() => { copiar.textContent = etiqueta; }, 1500);
      });
      lista.append(item);
    }
  }

  // ── Hoja ──────────────────────────────────────────────────────────────

  function pintarHoja() {
    const { width, height } = actual().basePdf;
    $('hoja-ancho').value = width;
    $('hoja-alto').value = height;
    const medida = `${width}x${height}`;
    $('hoja-tamano').value = [...$('hoja-tamano').options].some(o => o.value === medida) ? medida : '';
  }

  function cambiarHoja(width, height) {
    if (!(width >= 20 && width <= 1200 && height >= 20 && height <= 1200)) return pintarHoja();
    const plantilla = structuredClone(actual());
    plantilla.basePdf = { ...plantilla.basePdf, width, height };
    cambiarPlantilla(plantilla);
    pintarHoja();
  }

  // ── La plantilla como archivo ─────────────────────────────────────────

  function bajarPlantilla() {
    const enlace = document.createElement('a');
    enlace.href = URL.createObjectURL(new Blob([JSON.stringify(actual(), null, 2)], { type: 'application/json' }));
    enlace.download = 'plantilla.json';
    enlace.click();
    setTimeout(() => URL.revokeObjectURL(enlace.href), 1000);
  }

  // Lo cargado queda en la pantalla, como cualquier otro cambio: el servidor lo revisa al validar y al guardar.
  async function cargarPlantilla(archivo) {
    try {
      const plantilla = JSON.parse(await archivo.text());
      if (!plantilla?.basePdf || !Array.isArray(plantilla.schemas)) throw new Error('El archivo no es una plantilla de pdfme.');
      disenador.updateTemplate(plantilla);
    } catch (error) {
      avisar('alert-danger', 'No se pudo cargar el archivo. ' + (error instanceof SyntaxError ? 'Su contenido no es una plantilla válida.' : error.message));
      return;
    }
    pintarHoja();
    pintarEstado();
    $('json').textContent = JSON.stringify(actual(), null, 2);
    avisar('alert-info', 'Plantilla cargada en la pantalla: revísala y usa «Guardar borrador». Todavía no se guardó nada.');
  }

  // ── Vista previa ──────────────────────────────────────────────────────

  const valores = () => Object.fromEntries(datos.campos.map(c => [c.nombre, $('ejemplo-' + c.nombre).value]));
  let mostrarPdf;
  const refrescar = () => mostrarPdf(() => R.generar(datos, actual(), valores(), $('con-guia').checked));

  function datosDeEjemplo() {
    for (const campo of datos.campos) {
      const etiqueta = document.createElement('label');
      etiqueta.className = 'form-label small mb-0 mt-2';
      etiqueta.htmlFor = 'ejemplo-' + campo.nombre;
      etiqueta.textContent = campo.titulo;
      const entrada = document.createElement('input');
      entrada.className = 'form-control form-control-sm';
      entrada.id = etiqueta.htmlFor;
      entrada.value = campo.ejemplo;
      entrada.addEventListener('change', refrescar);
      $('ejemplos').append(etiqueta, entrada);
    }
    $('con-guia').addEventListener('change', refrescar);
  }

  function abrirPestana(nombre) {
    for (const boton of raiz.querySelectorAll('[role=tab]')) {
      const abierta = boton.dataset.pestana === nombre;
      boton.setAttribute('aria-selected', String(abierta));
      boton.classList.toggle('active', abierta);
      boton.tabIndex = abierta ? 0 : -1;
    }
    for (const panel of raiz.querySelectorAll('[data-panel]')) panel.hidden = panel.dataset.panel !== nombre;
    if (nombre === 'vista') refrescar();
    if (nombre === 'json') $('json').textContent = JSON.stringify(actual(), null, 2);
  }

  // ── Sesión ────────────────────────────────────────────────────────────

  // Diseñar no hace peticiones y la sesión vence por inactividad: mientras la persona trabaja, se avisa cada 5 minutos que sigue aquí.
  function mantenerSesion() {
    let trabajo = false;
    for (const evento of ['pointerdown', 'keydown']) document.addEventListener(evento, () => { trabajo = true; }, { capture: true, passive: true });
    setInterval(() => {
      if (!trabajo) return;
      trabajo = false;
      fetch(direccion('Sigo'), { headers: { 'X-Requested-With': 'XMLHttpRequest' } }).catch(() => { });
    }, 5 * 60 * 1000);
  }

  // ── Arranque ──────────────────────────────────────────────────────────

  async function iniciar() {
    if (!window.PDFME) throw new Error('No se descargó el diseñador. Revisa tu conexión y vuelve a cargar la página.');
    datos = R.leerDatos('datos-del-disenador');
    huella = datos.huella;
    const letras = await R.cargarLetras(datos.letras);
    disenador = new window.PDFME.Designer({
      domContainer: $('lienzo'), template: datos.plantilla, plugins: pluginsDelDisenador(),
      options: { lang: 'es', font: letras, theme: { token: { colorPrimary: '#1B63C9' } } }
    });
    guardado = JSON.stringify(actual());
    disenador.onChangeTemplate(() => { anotarVariables(); pintarEstado(); });
    mostrarPdf = R.visor($('vista'));
    listaDeCampos();
    datosDeEjemplo();
    pintarHoja();
    pintarEstado();
    $('cargando').remove();

    const pestanas = [...raiz.querySelectorAll('[role=tab]')];
    pestanas.forEach((boton, i) => {
      boton.addEventListener('click', () => abrirPestana(boton.dataset.pestana));
      boton.addEventListener('keydown', e => {
        const paso = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
        if (!paso) return;
        const otra = pestanas[(i + paso + pestanas.length) % pestanas.length];
        otra.focus();
        otra.click();
      });
    });

    $('hoja-tamano').addEventListener('change', e => { if (e.target.value) cambiarHoja(...e.target.value.split('x').map(Number)); });
    $('hoja-girar').addEventListener('click', () => { const { width, height } = actual().basePdf; cambiarHoja(height, width); });
    for (const id of ['hoja-ancho', 'hoja-alto'])
      $(id).addEventListener('change', () => cambiarHoja(Number($('hoja-ancho').value), Number($('hoja-alto').value)));

    $('b-guardar').addEventListener('click', () => ocupar(guardar));
    $('b-bajar-json').addEventListener('click', bajarPlantilla);
    $('b-cargar-json').addEventListener('click', () => $('archivo-json').click());
    $('archivo-json').addEventListener('change', e => {
      const [archivo] = e.target.files;
      e.target.value = '';   // así se puede volver a elegir el mismo archivo
      if (archivo) ocupar(() => cargarPlantilla(archivo));
    });
    $('b-validar').addEventListener('click', () => ocupar(validar));
    $('b-publicar')?.addEventListener('click', () => ocupar(async () => {
      if (hayCambios() && !await guardar()) return;
      location.href = $('b-publicar').dataset.destino;
    }));
    document.addEventListener('keydown', e => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); ocupar(guardar); }
    });
    window.addEventListener('beforeunload', e => { if (hayCambios()) e.preventDefault(); });
    mantenerSesion();
    raiz.querySelectorAll('[data-accion]').forEach(b => { b.disabled = false; });
  }

  iniciar().catch(error => {
    $('cargando')?.remove();
    avisar('alert-danger', 'No se pudo abrir el diseñador. ' + error.message);
  });
})();
