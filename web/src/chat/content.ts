export type Token =
  | { type: "text"; text: string }
  | { type: "mention"; userId: string }
  | { type: "link"; url: string; text: string };

const GUID = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
const MENTION = new RegExp(`<@(${GUID})>`, "g");
// Solo http y https: ningún otro esquema (javascript:, data:…) se reconoce como enlace.
const URL_PATTERN = /https?:\/\/[^\s<>]+/gi;

function trimUrl(raw: string): string {
  let url = raw;
  for (;;) {
    const last = url.at(-1);
    if (last && ".,;:!?'\"]}".includes(last)) url = url.slice(0, -1);
    else if (last === ")" && !url.includes("(")) url = url.slice(0, -1);
    else return url;
  }
}

/** Devuelve la URL normalizada si es http(s) válida; si no, null. */
export function safeHttpUrl(candidate: string): string | null {
  try {
    const parsed = new URL(candidate);
    return parsed.protocol === "http:" || parsed.protocol === "https:" ? parsed.href : null;
  } catch {
    return null;
  }
}

function pushText(tokens: Token[], text: string): void {
  if (!text) return;
  const last = tokens.at(-1);
  if (last?.type === "text") last.text += text;
  else tokens.push({ type: "text", text });
}

function linkify(tokens: Token[], text: string): void {
  let cursor = 0;
  for (const match of text.matchAll(URL_PATTERN)) {
    const raw = trimUrl(match[0]);
    const href = safeHttpUrl(raw);
    if (!href) continue;
    pushText(tokens, text.slice(cursor, match.index));
    tokens.push({ type: "link", url: href, text: raw });
    cursor = match.index + raw.length;
  }
  pushText(tokens, text.slice(cursor));
}

/**
 * Divide el contenido en texto, menciones (`<@id>`) y enlaces http(s). No produce HTML: el texto queda tal cual y
 * React lo escapa al pintarlo.
 */
export function tokenize(content: string): Token[] {
  const tokens: Token[] = [];
  let cursor = 0;
  for (const match of content.matchAll(MENTION)) {
    linkify(tokens, content.slice(cursor, match.index));
    tokens.push({ type: "mention", userId: match[1]!.toLowerCase() });
    cursor = match.index + match[0].length;
  }
  linkify(tokens, content.slice(cursor));
  return tokens;
}
