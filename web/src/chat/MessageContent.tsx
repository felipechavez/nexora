import { useMemo } from "react";
import type { Member } from "../api/types";
import { tokenize } from "./content";

/**
 * Contenido de un mensaje como texto plano: nunca se inserta HTML. Las menciones se resuelven con los miembros
 * conocidos y solo las URL http(s) se convierten en enlaces.
 */
export function MessageContent({ content, members, userId }: { content: string; members: readonly Member[]; userId: string }) {
  const tokens = useMemo(() => tokenize(content), [content]);
  return (
    <>
      {tokens.map((token, i) => {
        if (token.type === "text") return token.text;
        if (token.type === "link") {
          return <a key={i} href={token.url} target="_blank" rel="noopener noreferrer">{token.text}</a>;
        }
        const member = members.find((m) => m.userId.toLowerCase() === token.userId);
        const mine = token.userId === userId.toLowerCase();
        return (
          <span key={i} className={`mention${mine ? " mention-me" : ""}`}>
            {member ? `@${member.displayName}` : "@usuario desconocido"}
          </span>
        );
      })}
    </>
  );
}
