# pdfme para los reportes

pdfme es el diseñador visual de los reportes y el que genera el PDF en el navegador
(ADR-031, decisiones RP16, RP18 y RP20). La app sirve su propia copia: nada se carga de
un sitio externo.

| Archivo | Qué es |
|---|---|
| `package.json`, `package-lock.json` | Las versiones exactas (pdfme 6.2.8, esbuild 0.28.2, Arimo 0.4.3). |
| `entrada.js` | Lo que se usa de pdfme y los 9 tipos de elemento permitidos. Queda en `window.PDFME`. |
| `armar.mjs` | Arma `wwwroot/lib/pdfme` y escribe `armado.json`. |
| `licencias-adicionales.json` | Titulares de los paquetes MIT que no traen su texto de licencia. |
| `armado.json` | Versiones, tamaño y huella SHA-256 de cada archivo. Lo revisan las pruebas. |

Lo armado, en `wwwroot/lib/pdfme`: `pdfme.bundle.js`, `LICENCIAS.txt` y la fuente **Arimo**
(normal, negrita, cursiva y negrita cursiva), que mide lo mismo que Arial letra por letra.
Estos archivos no se editan a mano.

## Armar y comprobar

Node se necesita solo en el equipo de desarrollo; ni la compilación de la app ni el servidor lo usan.

```powershell
node herramientas/pdfme/armar.mjs --comprobar
```

Arma todo en una carpeta temporal y lo compara con lo que hay, sin escribir nada. Sin
`--comprobar`, escribe los archivos. Tarda unos 5 minutos porque instala los paquetes en la
carpeta temporal; así no queda `node_modules` dentro del repositorio.

## Cambiar de versión

1. Poner la versión exacta en `package.json` (sin `^` ni `~`); los cuatro paquetes `@pdfme/*` van iguales.
2. `npm install --package-lock-only --ignore-scripts` en esta carpeta.
3. `node herramientas/pdfme/armar.mjs` y correr `PaquetePdfmeTests`.
4. Probar en el navegador el diseñador y la impresión, y una hoja en papel: un cambio de
   pdfme puede mover el texto. Cada versión de un reporte guarda con qué versión de pdfme se hizo.
