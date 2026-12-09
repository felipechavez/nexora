import { render } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import type { Member } from "../api/types";
import { tokenize } from "./content";
import { fromWire, mentionQuery, toWire } from "./mentions";
import { MessageContent } from "./MessageContent";

const ME = "11111111-1111-4111-8111-111111111111";
const ANA = "22222222-2222-4222-8222-222222222222";
const members: Member[] = [
  { userId: ME, displayName: "Yo", avatarId: null, role: "Member", joinedAt: "2026-01-01T00:00:00Z" },
  { userId: ANA, displayName: "Ana María", avatarId: null, role: "Member", joinedAt: "2026-01-01T00:00:00Z" },
];

describe("menciones y enlaces", () => {
  it("separa texto, menciones y enlaces http(s) recortando la puntuación final", () => {
    expect(tokenize(`hola <@${ANA}> mira https://example.com/a?b=1, ok`)).toEqual([
      { type: "text", text: "hola " },
      { type: "mention", userId: ANA },
      { type: "text", text: " mira " },
      { type: "link", url: "https://example.com/a?b=1", text: "https://example.com/a?b=1" },
      { type: "text", text: ", ok" },
    ]);
  });

  it("javascript:, data: y similares no se convierten en enlace", () => {
    for (const text of ["javascript:alert(1)", "data:text/html,<b>x</b>", "ftp://example.com", "vbscript:x", "[x](javascript:alert(1))"]) {
      expect(tokenize(text).some((t) => t.type === "link")).toBe(false);
    }
  });

  it("renderiza el HTML como texto, sin elementos, y los enlaces con rel y target seguros", () => {
    const { container } = render(
      <p><MessageContent content={'<img src=x onerror=alert(1)> <script>x</script> http://example.com/p javascript:alert(1)'} members={members} userId={ME} /></p>,
    );
    expect(container.querySelector("img, script")).toBeNull();
    expect(container.textContent).toContain("<img src=x onerror=alert(1)>");
    const links = container.querySelectorAll("a");
    expect(links).toHaveLength(1);
    expect(links[0]!.getAttribute("href")).toBe("http://example.com/p");
    expect(links[0]!.getAttribute("rel")).toBe("noopener noreferrer");
    expect(links[0]!.getAttribute("target")).toBe("_blank");
  });

  it("muestra @nombre, resalta la propia y usa «usuario desconocido» si no se conoce", () => {
    const { container } = render(
      <p><MessageContent content={`<@${ME}> <@${ANA}> <@33333333-3333-4333-8333-333333333333>`} members={members} userId={ME} /></p>,
    );
    const spans = [...container.querySelectorAll(".mention")];
    expect(spans.map((s) => s.textContent)).toEqual(["@Yo", "@Ana María", "@usuario desconocido"]);
    expect(spans.map((s) => s.classList.contains("mention-me"))).toEqual([true, false, false]);
  });

  it("toWire convierte @nombre elegidos a <@id>, también con espacios, y fromWire lo revierte", () => {
    const picks = [{ userId: ANA, displayName: "Ana María" }, { userId: ME, displayName: "Yo" }];
    expect(toWire("hola @Ana María y @Yo, @Anita no", picks)).toBe(`hola <@${ANA}> y <@${ME}>, @Anita no`);
    const back = fromWire(`hola <@${ANA}> <@33333333-3333-4333-8333-333333333333>`, members);
    expect(back.text).toBe("hola @Ana María <@33333333-3333-4333-8333-333333333333>");
    expect(back.picks).toEqual([{ userId: ANA, displayName: "Ana María" }]);
  });

  it("detecta la consulta de autocompletado junto al cursor", () => {
    expect(mentionQuery("hola @An", 8)).toEqual({ start: 5, query: "An" });
    expect(mentionQuery("@", 1)).toEqual({ start: 0, query: "" });
    expect(mentionQuery("correo@dominio", 14)).toBeNull();
    expect(mentionQuery("hola @An y más", 14)).toBeNull();
  });
});
