// Lo único de pdfme que usa eGestion360. El paquete lo deja en window.PDFME.
import { Designer, Viewer } from '@pdfme/ui';
import { generate } from '@pdfme/generator';
import { PDFME_VERSION } from '@pdfme/common';
import { text, multiVariableText, table, image, barcodes, line, rectangle, ellipse } from '@pdfme/schemas';

// Los tipos de elemento permitidos en un reporte (ADR-031, RP12). La clave es el nombre que se ve en el diseñador.
// SVG queda fuera a propósito: es marcado que puede traer código.
const plugins = {
  'Texto': text,
  'Texto con variables': multiVariableText,
  'Tabla': table,
  'Imagen': image,
  'QR': barcodes.qrcode,
  'Código 128': barcodes.code128,
  'Línea': line,
  'Rectángulo': rectangle,
  'Elipse': ellipse,
};

export { Designer, Viewer, generate, plugins, PDFME_VERSION };
