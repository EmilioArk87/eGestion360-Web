// Arma el PDF de un reporte hecho con el diseñador (ADR-031, Fase 2). Lo usan el diseñador, la vista de una versión y la impresión.
// Los datos llegan en un <script type="application/json">: { plantilla, prefijoGuia, campos, letras, huella }.
(function () {
  'use strict';

  let fuentes = null;

  /** Lo que dejó el servidor en la página. */
  function leerDatos(id) {
    const datos = JSON.parse(document.getElementById(id).textContent);
    datos.plantilla = JSON.parse(datos.plantilla);
    return datos;
  }

  /** Las letras de la app, descargadas una vez. La primera es la que se usa si un texto no dice ninguna. */
  function cargarLetras(letras) {
    fuentes ??= Promise.all(Object.entries(letras).map(async ([nombre, direccion], i) => {
      const respuesta = await fetch(direccion);
      if (!respuesta.ok) throw new Error(`No se pudo cargar la letra «${nombre}».`);
      return [nombre, { data: await respuesta.arrayBuffer(), fallback: i === 0, subset: true }];
    })).then(Object.fromEntries).catch(error => { fuentes = null; throw error; });
    return fuentes;
  }

  // Lo que va entre llaves en una plantilla es una expresión. Un dato es solo texto: sin llaves no se puede confundir con una.
  const comoTexto = valor => String(valor ?? '').replaceAll('{', '(').replaceAll('}', ')');

  /** Los campos que un texto lleva entre llaves. Salen del texto: la lista que guarda pdfme puede quedar atrás al escribir en la hoja. */
  const variablesDe = texto => [...new Set([...String(texto ?? '').matchAll(/\{([^{}]*)\}/g)].map(m => m[1]))];

  /** Lo que recibe pdfme: un texto por campo y, para cada texto con variables, sus variables. */
  function entradas(plantilla, valores) {
    const textos = Object.fromEntries(Object.entries(valores).map(([campo, valor]) => [campo, comoTexto(valor)]));
    const entrada = { ...textos };
    for (const elemento of plantilla.schemas.flat()) {
      if (elemento.type === 'multiVariableText' && !elemento.readOnly)
        entrada[elemento.name] = JSON.stringify(Object.fromEntries(variablesDe(elemento.text).map(v => [v, textos[v] ?? ''])));
      else if (elemento.required && !elemento.readOnly && !entrada[elemento.name])
        throw new Error(`Falta el dato «${elemento.name}», que el formato marca como obligatorio.`);
    }
    return entrada;
  }

  /** La plantilla sin los elementos de la guía: lo que de verdad se imprime sobre la hoja. */
  function sinGuia(plantilla, prefijo) {
    return { ...plantilla, schemas: plantilla.schemas.map(pagina => pagina.filter(e => !e.name.startsWith(prefijo))) };
  }

  /** El PDF, como Blob. Con `guia` lleva también las marcas de la hoja impresa, para calibrar. */
  async function generar(datos, plantilla, valores, guia) {
    const { generate, plugins } = window.PDFME;
    const template = guia ? plantilla : sinGuia(plantilla, datos.prefijoGuia);
    const bytes = await generate({ template, inputs: [entradas(template, valores)], plugins, options: { font: await cargarLetras(datos.letras) } });
    return new Blob([bytes], { type: 'application/pdf' });
  }

  /** Los valores inventados de la fuente, un texto por campo. */
  const ejemplo = datos => Object.fromEntries(datos.campos.map(c => [c.nombre, c.ejemplo]));

  /**
   * Muestra el PDF en el panel `raiz`, que trae [data-marco] (iframe) y [data-aviso], y en la vista previa además los enlaces
   * [data-abrir] y [data-bajar].
   * Devuelve la función que lo vuelve a armar. Si se pide otro antes de terminar, gana el último.
   */
  function visor(raiz) {
    const parte = nombre => raiz.querySelector(`[data-${nombre}]`);
    let direccion = null;
    let turno = 0;
    return async function mostrar(armar) {
      const mio = ++turno;
      const aviso = parte('aviso');
      aviso.className = 'small text-muted';
      aviso.textContent = 'Preparando el PDF…';
      let pdf;
      try {
        pdf = await armar();
      } catch (error) {
        if (mio !== turno) return;
        aviso.className = 'small text-danger';
        aviso.textContent = 'No se pudo armar el PDF. ' + error.message;
        return;
      }
      if (mio !== turno) return;
      if (direccion) URL.revokeObjectURL(direccion);
      direccion = URL.createObjectURL(pdf);
      parte('marco').src = direccion;
      for (const enlace of [parte('abrir'), parte('bajar')].filter(Boolean)) {
        enlace.href = direccion;
        enlace.classList.remove('disabled');
      }
      aviso.textContent = 'Imprime en «Tamaño real (100 %)», sin ajustar a la página.';
    };
  }

  window.EG360Reportes = { leerDatos, cargarLetras, variablesDe, generar, ejemplo, visor };
})();
