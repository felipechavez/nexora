import type { ReactNode } from "react";

/** Iconos de estado. Llevan texto alternativo: el estado no puede depender solo del dibujo. */
function Icon({ label, children }: { label: string; children: ReactNode }) {
  return (
    <svg className="voice-icon" role="img" aria-label={label} viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <title>{label}</title>
      {children}
    </svg>
  );
}

export function MutedIcon() {
  return (
    <Icon label="Silenciado">
      <path d="M12 3a3 3 0 0 0-3 3v5a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3z" />
      <path d="M19 11a7 7 0 0 1-12 5M5 11a7 7 0 0 0 .5 2.6M12 18v3" />
      <path d="M3 3l18 18" />
    </Icon>
  );
}

export function DeafenedIcon() {
  return (
    <Icon label="Ensordecido">
      <path d="M4 14v-2a8 8 0 0 1 13.5-5.8M20 12v2" />
      <path d="M4 14h3v5H5a1 1 0 0 1-1-1zM17 14h3v4a1 1 0 0 1-1 1h-2z" />
      <path d="M3 3l18 18" />
    </Icon>
  );
}
