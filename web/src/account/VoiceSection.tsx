import { Room } from "livekit-client";
import { useEffect, useState } from "react";
import { Alert } from "../components/Alert";
import { loadDevice, saveDevice, supportsOutputSelection, type DeviceKind } from "../voice/devices";
import { useVoice } from "../voice/VoiceContext";

interface Option {
  deviceId: string;
  label: string;
}

function toOptions(list: MediaDeviceInfo[], fallback: string): Option[] {
  return list.filter((d) => d.deviceId).map((d, i) => ({ deviceId: d.deviceId, label: d.label || `${fallback} ${i + 1}` }));
}

function DeviceSelect({ id, label, kind, options, value, onChange }: {
  id: string; label: string; kind: DeviceKind; options: Option[]; value: string; onChange: (kind: DeviceKind, deviceId: string) => void;
}) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select id={id} value={value} disabled={options.length === 0} onChange={(e) => onChange(kind, e.target.value)}>
        <option value="">Predeterminado</option>
        {options.map((d) => <option key={d.deviceId} value={d.deviceId}>{d.label}</option>)}
      </select>
    </div>
  );
}

/**
 * Voz y audio: micrófono y altavoz. La elección se guarda con la misma clave que usa el panel de voz; con una llamada
 * activa se aplica a la sala sin cortarla (`setDevice`, que también la guarda).
 */
export function VoiceSection() {
  const { session, setDevice } = useVoice();
  const inCall = !!session && session.status !== "disconnected";
  const outputSelectable = supportsOutputSelection();
  const [inputs, setInputs] = useState<Option[]>([]);
  const [outputs, setOutputs] = useState<Option[]>([]);
  const [saved, setSaved] = useState<Record<DeviceKind, string>>(() => ({
    audioinput: loadDevice("audioinput") ?? "", audiooutput: loadDevice("audiooutput") ?? "",
  }));

  // Sin permiso de micrófono el navegador lista los dispositivos sin deviceId ni etiqueta.
  const [needsPermission, setNeedsPermission] = useState(false);
  const [permissionError, setPermissionError] = useState<string | null>(null);

  const list = (askPermission: boolean) => Promise.all([
    Room.getLocalDevices("audioinput", askPermission),
    outputSelectable ? Room.getLocalDevices("audiooutput", askPermission) : Promise.resolve([]),
  ]);

  function apply([ins, outs]: MediaDeviceInfo[][]) {
    const options = toOptions(ins ?? [], "Micrófono");
    setInputs(options);
    setOutputs(toOptions(outs ?? [], "Altavoz"));
    setNeedsPermission(options.length === 0);
  }

  useEffect(() => {
    let active = true;
    Promise.all([
      Room.getLocalDevices("audioinput", false),
      outputSelectable ? Room.getLocalDevices("audiooutput", false) : Promise.resolve([]),
    ]).then((result) => {
      if (!active) return;
      const options = toOptions(result[0], "Micrófono");
      setInputs(options);
      setOutputs(toOptions(result[1], "Altavoz"));
      setNeedsPermission(options.length === 0);
    }, () => undefined);
    return () => {
      active = false;
    };
  }, [outputSelectable]);

  async function allowAccess() {
    setPermissionError(null);
    try {
      apply(await list(true));
    } catch {
      setPermissionError("No se pudo acceder al micrófono. Permítelo para este sitio en los ajustes de tu navegador.");
    }
  }

  function change(kind: DeviceKind, deviceId: string) {
    if (inCall) setDevice(kind, deviceId);
    else saveDevice(kind, deviceId || null);
    setSaved((current) => ({ ...current, [kind]: deviceId }));
  }

  return (
    <section aria-labelledby="voice-settings-title">
      <h2 id="voice-settings-title">Voz y audio</h2>
      <DeviceSelect id="settings-voice-input" label="Micrófono" kind="audioinput" options={inputs}
        value={inCall ? session.inputId : saved.audioinput} onChange={change} />
      {outputSelectable ? (
        <DeviceSelect id="settings-voice-output" label="Altavoz" kind="audiooutput" options={outputs}
          value={inCall ? session.outputId : saved.audiooutput} onChange={change} />
      ) : (
        <p className="hint">Tu navegador no permite elegir el altavoz desde la página: se usa el predeterminado del sistema.</p>
      )}
      {!inCall && needsPermission && (
        <p>
          <button type="button" className="secondary" onClick={() => void allowAccess()}>Permitir acceso al micrófono</button>
        </p>
      )}
      <Alert message={permissionError} />
      {inCall && <Alert message={session.notice} />}
      <p className="hint">
        {inCall ? "El cambio se aplica a la llamada actual sin cortarla." : "Se usará la próxima vez que entres en un canal de voz."}
      </p>
    </section>
  );
}
