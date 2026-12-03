import { DOMParser, XMLSerializer, type Element as XElement } from "@xmldom/xmldom";
import xpath from "xpath";

/**
 * XML helpers for nt8bridge-apply (T-058). Plain element paths only (the allow-list rules enforce it); the text of the
 * one matching element is replaced. No DTD, no entities: xmldom does not fetch anything.
 */
export type XmlDoc = ReturnType<DOMParser["parseFromString"]>;

export function parseXml(text: string): XmlDoc {
  return new DOMParser({
    onError: (level, msg) => {
      if (level !== "warning") throw new Error(`not valid XML: ${msg}`);
    },
  }).parseFromString(text, "text/xml");
}

/** The elements an xpath matches (xpath's select typed loosely on purpose: only element nodes count). */
function select(doc: XmlDoc, path: string): XElement[] {
  const found = xpath.select(path, doc as unknown as Node) as unknown;
  return (Array.isArray(found) ? found : []).filter((n) => (n as { nodeType: number }).nodeType === 1) as XElement[];
}

/** The text of the one element at `path`, or an error saying 0 or N matched. */
export function readOne(doc: XmlDoc, path: string): { ok: true; value: string; el: XElement } | { ok: false; error: string } {
  const nodes = select(doc, path);
  if (nodes.length !== 1) return { ok: false, error: `${path} matched ${nodes.length} elements (expected 1)` };
  return { ok: true, value: nodes[0].textContent ?? "", el: nodes[0] };
}

/** Replaces the text of the one element at `path`. Returns the old text, or an error (then nothing changed). */
export function setOne(doc: XmlDoc, path: string, value: string): { ok: true; from: string } | { ok: false; error: string } {
  const r = readOne(doc, path);
  if (!r.ok) return r;
  if (r.el.childNodes.length > 0 && Array.from({ length: r.el.childNodes.length }, (_, i) => r.el.childNodes.item(i)).some((c) => c && c.nodeType === 1))
    return { ok: false, error: `${path} has child elements: not a single value` };
  while (r.el.firstChild) r.el.removeChild(r.el.firstChild);
  r.el.appendChild(doc.createTextNode(value));
  return { ok: true, from: r.value };
}

export function serializeXml(doc: XmlDoc): string {
  return new XMLSerializer().serializeToString(doc);
}
