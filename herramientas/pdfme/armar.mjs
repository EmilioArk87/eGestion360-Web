// Arma el paquete de pdfme que sirve la app (ADR-031, RP20). Ver LEEME.md.
//   node herramientas/pdfme/armar.mjs              arma y escribe wwwroot/lib/pdfme y armado.json
//   node herramientas/pdfme/armar.mjs --comprobar  arma y compara con lo que hay; no escribe nada
// Instala en una carpeta temporal para no dejar node_modules en el repositorio (que está en OneDrive).
import { execSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const aqui = path.dirname(fileURLToPath(import.meta.url));
const destino = path.resolve(aqui, '..', '..', 'wwwroot', 'lib', 'pdfme');
const manifiesto = path.join(aqui, 'armado.json');
const soloComprobar = process.argv.includes('--comprobar');

const FUENTES = {
  'fuentes/Arimo-Regular.ttf': '400Regular/Arimo_400Regular.ttf',
  'fuentes/Arimo-Bold.ttf': '700Bold/Arimo_700Bold.ttf',
  'fuentes/Arimo-Italic.ttf': '400Regular_Italic/Arimo_400Regular_Italic.ttf',
  'fuentes/Arimo-BoldItalic.ttf': '700Bold_Italic/Arimo_700Bold_Italic.ttf',
  'fuentes/LICENCIA-Arimo-OFL.txt': 'LICENSE_FONT',
};

// Imagen de relleno que form-render (dentro de @pdfme/ui) pide a un CDN: se cambia por un punto transparente.
const IMAGEN_DE_CDN = /https:\/\/img\.alicdn\.com\/[^"'`]+/g;
const PUNTO_TRANSPARENTE = 'data:image/gif;base64,R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw==';

const MIT = `Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.`;

const leerJson = ruta => JSON.parse(fs.readFileSync(ruta, 'utf8'));
const huella = datos => createHash('sha256').update(datos).digest('hex');

async function armarPaquete(trabajo) {
  const esbuild = createRequire(path.join(trabajo, 'package.json'))('esbuild');
  const resultado = await esbuild.build({
    absWorkingDir: trabajo,
    entryPoints: ['entrada.js'],
    outfile: 'pdfme.bundle.js',
    bundle: true,
    minify: true,
    format: 'iife',
    globalName: 'PDFME',
    platform: 'browser',
    charset: 'utf8',
    legalComments: 'eof',
    // Ramas de Node que el navegador nunca ejecuta.
    external: ['node:*'],
    // clawpdf usa import.meta.url, que no existe en un script clásico; sin esto falla al cargar («Failed to construct 'URL'»).
    define: { 'import.meta.url': '__PDFME_BASE__' },
    banner: { js: 'var __PDFME_BASE__=(document.currentScript&&document.currentScript.src)||location.href;' },
    metafile: true,
    write: false,
    logLevel: 'warning',
  });
  await esbuild.stop(); // Si sigue abierto, Windows no deja borrar la carpeta temporal.
  const texto = resultado.outputFiles[0].text;
  const veces = (texto.match(IMAGEN_DE_CDN) ?? []).length;
  if (veces !== 1) throw new Error(`Se esperaba 1 imagen de alicdn.com en el paquete y hay ${veces}: revisar IMAGEN_DE_CDN.`);
  return { codigo: Buffer.from(texto.replace(IMAGEN_DE_CDN, PUNTO_TRANSPARENTE), 'utf8'), meta: resultado.metafile };
}

// Los paquetes que van dentro: los que junta esbuild y los que pdfme ya trae empaquetados (se leen de sus mapas).
function paquetesIncluidos(trabajo, meta) {
  const deRuta = ruta => ruta.replaceAll('\\', '/').match(/^(?:.*\/)?node_modules\/((?:@[^/]+\/)?[^/]+)/)?.[1];
  const paquetes = new Map();
  for (const [entrada, uso] of Object.entries(Object.values(meta.outputs)[0].inputs)) {
    if (!uso.bytesInOutput || !deRuta(entrada)) continue;
    const nombre = deRuta(entrada);
    const raiz = entrada.slice(0, entrada.lastIndexOf('node_modules/') + 'node_modules/'.length + nombre.length);
    paquetes.set(nombre, path.join(trabajo, raiz));
    const mapa = path.join(trabajo, entrada + '.map');
    if (!fs.existsSync(mapa)) continue;
    for (const fuente of leerJson(mapa).sources) {
      const interno = deRuta(fuente);
      if (interno && !paquetes.has(interno)) paquetes.set(interno, path.join(trabajo, 'node_modules', interno));
    }
  }
  return new Map([...paquetes].sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)));
}

function armarLicencias(trabajo, meta) {
  const adicionales = leerJson(path.join(aqui, 'licencias-adicionales.json'));
  const porTexto = new Map();
  const sinTexto = [];
  const faltan = [];
  const paquetes = paquetesIncluidos(trabajo, meta);
  for (const [nombre, carpeta] of paquetes) {
    const archivos = fs.existsSync(carpeta)
      ? fs.readdirSync(carpeta).filter(a => /^(licen[sc]e|copying|notice|third_party)/i.test(a)).sort()
      : [];
    if (archivos.length) {
      const texto = archivos.map(a => fs.readFileSync(path.join(carpeta, a), 'utf8').replace(/\r\n?/g, '\n').trim()).join('\n\n');
      const licencia = leerJson(path.join(carpeta, 'package.json')).license ?? 'ver texto';
      const grupo = porTexto.get(texto) ?? [];
      grupo.push(`${nombre} (${licencia})`);
      porTexto.set(texto, grupo);
    } else if (adicionales[nombre]?.licencia === 'MIT') sinTexto.push(`${nombre}: ${adicionales[nombre].titular}`);
    else faltan.push(nombre);
  }
  if (faltan.length) throw new Error(`Sin texto de licencia; agregarlos a licencias-adicionales.json: ${faltan.join(', ')}`);

  const raya = '='.repeat(78);
  const partes = [
    'Licencias de terceros de pdfme.bundle.js',
    '',
    'Este archivo lo escribe herramientas/pdfme/armar.mjs; no se edita a mano.',
    `${paquetes.size} paquetes van dentro de pdfme.bundle.js. La fuente Arimo tiene su licencia en fuentes/LICENCIA-Arimo-OFL.txt.`,
    'La fuente Roboto, incluida en @pdfme/common: Copyright 2011 Google Inc., Apache License 2.0',
    '(https://www.apache.org/licenses/LICENSE-2.0; el texto completo está abajo, en @swc/helpers).',
  ];
  for (const [texto, nombres] of porTexto) partes.push('', raya, ...nombres, raya, '', texto);
  partes.push('', raya, 'Paquetes con licencia MIT que no traen su texto:', ...sinTexto, raya, '', 'The MIT License (MIT)', '', MIT, '');
  return { texto: Buffer.from(partes.join('\n'), 'utf8'), cuantos: paquetes.size };
}

function listar(carpeta) {
  if (!fs.existsSync(carpeta)) return [];
  return fs.readdirSync(carpeta, { recursive: true, withFileTypes: true })
    .filter(e => e.isFile())
    .map(e => path.relative(carpeta, path.join(e.parentPath, e.name)).replaceAll('\\', '/'))
    .sort();
}

const trabajo = fs.mkdtempSync(path.join(os.tmpdir(), 'egestion-pdfme-'));
try {
  for (const archivo of ['package.json', 'package-lock.json', 'entrada.js']) fs.copyFileSync(path.join(aqui, archivo), path.join(trabajo, archivo));
  console.log(`Instalando las versiones de package-lock.json en ${trabajo}`);
  execSync('npm ci --ignore-scripts --no-audit --no-fund', { cwd: trabajo, stdio: ['ignore', 'ignore', 'inherit'] });

  const { codigo, meta } = await armarPaquete(trabajo);
  const licencias = armarLicencias(trabajo, meta);
  const archivos = new Map([['LICENCIAS.txt', licencias.texto], ['pdfme.bundle.js', codigo]]);
  const arimo = path.join(trabajo, 'node_modules', '@expo-google-fonts', 'arimo');
  for (const [nombre, origen] of Object.entries(FUENTES)) archivos.set(nombre, fs.readFileSync(path.join(arimo, origen)));

  const { dependencies, devDependencies } = leerJson(path.join(aqui, 'package.json'));
  const armado = {
    versiones: { ...dependencies, ...devDependencies },
    archivos: Object.fromEntries([...archivos].sort(([a], [b]) => (a < b ? -1 : 1)).map(([n, d]) => [n, { bytes: d.length, sha256: huella(d) }])),
  };

  if (soloComprobar) {
    const distintos = [...archivos].filter(([n, d]) => !fs.existsSync(path.join(destino, n)) || huella(fs.readFileSync(path.join(destino, n))) !== huella(d)).map(([n]) => n);
    const sobran = listar(destino).filter(n => !archivos.has(n));
    const manifiestoIgual = fs.existsSync(manifiesto) && JSON.stringify(leerJson(manifiesto)) === JSON.stringify(armado);
    if (distintos.length || sobran.length || !manifiestoIgual) {
      console.error(`NO coincide. Distintos o faltan: ${distintos.join(', ') || 'ninguno'}. Sobran: ${sobran.join(', ') || 'ninguno'}. armado.json: ${manifiestoIgual ? 'igual' : 'distinto'}.`);
      process.exitCode = 1;
    } else console.log(`Coincide: ${archivos.size} archivos iguales a los de wwwroot/lib/pdfme.`);
  } else {
    for (const [nombre, datos] of archivos) {
      const ruta = path.join(destino, nombre);
      fs.mkdirSync(path.dirname(ruta), { recursive: true });
      fs.writeFileSync(ruta, datos);
    }
    fs.writeFileSync(manifiesto, JSON.stringify(armado, null, 2).replaceAll('\n', '\r\n') + '\r\n');
    console.log(`Listo: ${licencias.cuantos} paquetes adentro, ${(codigo.length / 1048576).toFixed(2)} MB.`);
    for (const [nombre, d] of Object.entries(armado.archivos)) console.log(`  ${nombre}  ${d.bytes} bytes  ${d.sha256.slice(0, 12)}`);
  }
} finally {
  fs.rmSync(trabajo, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 });
}
