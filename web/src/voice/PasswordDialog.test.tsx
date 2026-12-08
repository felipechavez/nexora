import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { MIN_PASSWORD_LENGTH } from "./e2ee";
import { PasswordDialog } from "./PasswordDialog";

afterEach(cleanup);

function open(onSubmit = vi.fn(), onClose = vi.fn(), changing = false) {
  render(<PasswordDialog channelName="secreto" changing={changing} onSubmit={onSubmit} onClose={onClose} />);
  return { onSubmit, onClose, input: screen.getByLabelText("Contraseña del canal") as HTMLInputElement };
}

describe("PasswordDialog", () => {
  it("es un campo de contraseña que los gestores y el navegador no deben guardar", () => {
    const { input } = open();
    expect(input.type).toBe("password");
    expect(input.autocomplete).toBe("new-password");
    expect(input.closest("form")).toBeNull(); // sin envío nativo de formulario
    expect(input.getAttribute("name")).toBeNull();
    expect(input.getAttribute("data-lpignore")).toBe("true");
    expect(input.getAttribute("data-1p-ignore")).toBe("true");
  });

  it("avisa si es demasiado corta y no la entrega", () => {
    const { input, onSubmit } = open();
    fireEvent.change(input, { target: { value: "a".repeat(MIN_PASSWORD_LENGTH - 1) } });
    fireEvent.click(screen.getByRole("button", { name: "Entrar" }));
    expect(screen.getByText(/al menos/)).toBeTruthy();
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it("entrega una contraseña válida y limpia el campo; el texto avisa de que no se puede recuperar", () => {
    const { input, onSubmit } = open();
    expect(screen.getByText(/no se puede recuperar/)).toBeTruthy();
    fireEvent.change(input, { target: { value: "contrasena-ficticia-123" } });
    fireEvent.click(screen.getByRole("button", { name: "Entrar" }));
    expect(onSubmit).toHaveBeenCalledWith("contrasena-ficticia-123");
    expect(input.value).toBe("");
  });

  it("Enter en el campo la entrega", () => {
    const { input, onSubmit } = open();
    fireEvent.change(input, { target: { value: "contrasena-ficticia-123" } });
    fireEvent.keyDown(input, { key: "Enter" });
    expect(onSubmit).toHaveBeenCalledWith("contrasena-ficticia-123");
  });

  it("al reintroducirla se ofrece volver a entrar", () => {
    open(vi.fn(), vi.fn(), true);
    expect(screen.getByRole("button", { name: "Volver a entrar" })).toBeTruthy();
  });
});
