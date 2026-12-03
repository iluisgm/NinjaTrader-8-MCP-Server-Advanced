import type { PhotoSize, TelegramMessage } from "../botapi.js";

/** An image the model may look at. `data` is base64; bytes never touch disk or logs. */
export interface ModelImage { mime: "image/png" | "image/jpeg" | "image/gif" | "image/webp"; data: string; label: string }
/** What the host can fetch from the chat; implemented over the Bot API in main.ts. */
export interface ImageSource { download(fileId: string, maxBytes: number, signal: AbortSignal): Promise<Uint8Array> }
export interface ImageRef { fileId: string; size?: number }
export const IMAGE_LIMITS = { bytes: 5 * 1024 * 1024, perMessage: 10, retained: 6, retainedBytes: 20 * 1024 * 1024, pending: 10, pendingMs: 10 * 60000, albumSettleMs: 1500 } as const;

/** The format comes from the file's own bytes, never from a name or a MIME string the sender controls. */
export function sniffImage(bytes: Uint8Array): ModelImage["mime"] | undefined {
  const b = bytes;
  if (b.length >= 8 && b[0] === 0x89 && b[1] === 0x50 && b[2] === 0x4e && b[3] === 0x47 && b[4] === 0x0d && b[5] === 0x0a && b[6] === 0x1a && b[7] === 0x0a) return "image/png";
  if (b.length >= 3 && b[0] === 0xff && b[1] === 0xd8 && b[2] === 0xff) return "image/jpeg";
  if (b.length >= 6 && b[0] === 0x47 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x38 && (b[4] === 0x37 || b[4] === 0x39) && b[5] === 0x61) return "image/gif";
  if (b.length >= 12 && b[0] === 0x52 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x46 && b[8] === 0x57 && b[9] === 0x45 && b[10] === 0x42 && b[11] === 0x50) return "image/webp";
}
/** Telegram resizes photos to several JPEG sizes; take the largest one that fits the model limit. */
export function pickPhoto(sizes: PhotoSize[] | undefined): ImageRef | undefined {
  if (!Array.isArray(sizes)) return;
  const usable = sizes.filter((s) => typeof s?.file_id === "string" && s.file_id.length > 0 && s.file_id.length <= 256
    && Number.isFinite(s.width) && Number.isFinite(s.height) && (s.file_size === undefined || Number.isFinite(s.file_size) && s.file_size <= IMAGE_LIMITS.bytes));
  usable.sort((a, b) => b.width * b.height - a.width * a.height);
  return usable[0] && { fileId: usable[0].file_id, size: usable[0].file_size };
}
export type MessageImage = { ref: ImageRef } | { refused: "TOO_LARGE" | "UNSUPPORTED" };
/** A photo, or a document the sender says is an image. Anything else is not an image message. */
export function messageImage(message: TelegramMessage): MessageImage | undefined {
  if (message.photo?.length) {
    const ref = pickPhoto(message.photo);
    return ref ? { ref } : { refused: "TOO_LARGE" };
  }
  const document = message.document;
  if (document && /^image\//i.test(document.mime_type ?? "")) {
    if (!/^image\/(png|jpeg|gif|webp)$/i.test(document.mime_type!)) return { refused: "UNSUPPORTED" };
    if (typeof document.file_id !== "string" || !document.file_id || document.file_id.length > 256) return { refused: "UNSUPPORTED" };
    if (document.file_size !== undefined && (!Number.isFinite(document.file_size) || document.file_size > IMAGE_LIMITS.bytes)) return { refused: "TOO_LARGE" };
    return { ref: { fileId: document.file_id, size: document.file_size } };
  }
}
export async function fetchImage(source: ImageSource, ref: ImageRef, label: string, signal: AbortSignal): Promise<ModelImage> {
  const bytes = await source.download(ref.fileId, IMAGE_LIMITS.bytes, signal);
  if (bytes.length === 0 || bytes.length > IMAGE_LIMITS.bytes) throw new Error("IMAGE_SIZE");
  const mime = sniffImage(bytes);
  if (!mime) throw new Error("IMAGE_FORMAT");
  return { mime, data: Buffer.from(bytes).toString("base64"), label };
}
export const imageBytes = (image: ModelImage): number => Math.floor(image.data.length * 3 / 4);
export function fromPng(bytes: Uint8Array, label: string): ModelImage | undefined {
  if (sniffImage(bytes) !== "image/png" || bytes.length > IMAGE_LIMITS.bytes) return;
  return { mime: "image/png", data: Buffer.from(bytes).toString("base64"), label };
}
/** One text line listing the attached images in order, so the model can cite "image 2". */
export function imageIndex(images: readonly ModelImage[]): string {
  return `Attached images, in order: ${images.map((image, n) => `#${n + 1} ${image.label}`).join("; ")}.`;
}
