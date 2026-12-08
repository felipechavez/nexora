import { useEffect, useRef, useState } from "react";
import { ScreenIcon } from "../components/icons";
import { supportsFullscreen } from "./screen";
import { useVoice } from "./VoiceContext";

/** Vista de transmisiones de la sala: una en grande (la elegida) y la lista de todas. El vídeo solo se pide mientras se mira. */
export function StreamStage() {
  const { session, watch, attachVideo } = useVoice();
  const videoRef = useRef<HTMLVideoElement>(null);
  const boxRef = useRef<HTMLDivElement>(null);
  const [fullscreen, setFullscreen] = useState(false);

  const watching = session?.watching ?? null;
  useEffect(() => {
    const element = videoRef.current;
    if (!element || !watching) return;
    return attachVideo(watching, element);
  }, [watching, attachVideo]);

  useEffect(() => {
    const update = () => setFullscreen(document.fullscreenElement !== null && document.fullscreenElement === boxRef.current);
    document.addEventListener("fullscreenchange", update);
    return () => {
      document.removeEventListener("fullscreenchange", update);
      // Al salir de la vista no puede quedar una pantalla completa huérfana.
      if (document.fullscreenElement?.classList.contains("stage-viewer")) void document.exitFullscreen().catch(() => undefined);
    };
  }, []);

  if (!session) return null;
  const streams = session.streams;
  const watched = streams.find((s) => s.userId === watching);

  const toggleFullscreen = () => {
    const box = boxRef.current;
    if (!box) return;
    if (document.fullscreenElement) void document.exitFullscreen().catch(() => undefined);
    else void box.requestFullscreen().catch(() => undefined);
  };

  return (
    <section className="stage" aria-label="Transmisiones de la sala">
      {watched ? (
        <div className="stage-viewer" ref={boxRef} data-fullscreen={fullscreen ? "true" : "false"}>
          <video
            ref={videoRef}
            className="stage-video"
            data-testid="stream-video"
            aria-label={`${watched.local ? "Vista previa de tu pantalla" : `Pantalla de ${watched.name}`}`}
            autoPlay
            playsInline
            muted
          />
          {!watched.live && <p className="stage-loading" role="status">Cargando la transmisión…</p>}
          <div className="stage-toolbar">
            <span className="stage-title">{watched.local ? "Vista previa de tu pantalla" : `Pantalla de ${watched.name}`}</span>
            {supportsFullscreen() && (
              <button type="button" className="secondary" aria-pressed={fullscreen} onClick={toggleFullscreen}>Pantalla completa</button>
            )}
            <button type="button" className="secondary" onClick={() => watch(null)}>Dejar de ver</button>
          </div>
        </div>
      ) : (
        <div className="channel-empty stage-empty">
          <span className="channel-empty-mark" aria-hidden="true"><ScreenIcon size={30} /></span>
          <h3 className="channel-empty-title">
            {streams.length === 0 ? "Nadie está compartiendo pantalla ahora mismo." : "Elige una transmisión para verla."}
          </h3>
          {streams.length === 0 && <p className="channel-empty-text">Cuando alguien comparta pantalla en una sala de voz, aparecerá aquí.</p>}
        </div>
      )}

      {streams.length > 0 && (
        <ul className="stream-list" aria-label="Transmisiones activas">
          {streams.map((s) => {
            const isWatched = s.userId === watching;
            const label = s.local ? "tu pantalla" : `la transmisión de ${s.name}`;
            return (
              <li key={s.userId} data-testid="stream-item">
                <span className="member-name">{s.local ? "Tu pantalla" : s.name}</span>
                <span className="live-badge">En vivo</span>
                {s.audio && <span className="hint">con audio</span>}
                <button type="button" className="secondary" aria-label={`${isWatched ? "Dejar de ver" : s.local ? "Ver vista previa de" : "Ver"} ${label}`} onClick={() => watch(isWatched ? null : s.userId)}>
                  {isWatched ? "Dejar de ver" : s.local ? "Vista previa" : "Ver"}
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
