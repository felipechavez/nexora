import { afterEach, describe, expect, it } from "vitest";
import { loadDevice, saveDevice } from "./devices";

afterEach(() => localStorage.clear());

describe("dispositivos recordados", () => {
  it("guarda y recupera la elección de cada tipo por separado", () => {
    saveDevice("audioinput", "mic-1");
    saveDevice("audiooutput", "spk-1");
    expect(loadDevice("audioinput")).toBe("mic-1");
    expect(loadDevice("audiooutput")).toBe("spk-1");
  });

  it("guardar null olvida la elección", () => {
    saveDevice("audioinput", "mic-1");
    saveDevice("audioinput", null);
    expect(loadDevice("audioinput")).toBeNull();
  });
});
