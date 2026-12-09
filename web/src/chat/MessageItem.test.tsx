import { cleanup, render, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Member } from "../api/types";
import { clearAvatarCache } from "../profile/avatarCache";
import { MessageItem } from "./MessageItem";
import { msg } from "./testData";

vi.mock("../api/client", () => ({
  accountApi: { avatarUrl: vi.fn(async () => ({ url: "https://s3.example.com/luis.webp", expiresAt: new Date(Date.now() + 3_600_000).toISOString() })) },
  attachmentsApi: { prepare: vi.fn() },
}));

beforeEach(() => clearAvatarCache());
afterEach(cleanup);

const luis: Member = { userId: "u2", displayName: "Luis", avatarId: "a1", role: "Member", joinedAt: "2026-01-01T00:00:00Z", online: true };

function renderItem(members: Member[]) {
  return render(
    <ul>
      <MessageItem serverId="s1" message={msg(1)} grouped={false} members={members} userId="u1" canModerate={false}
        onEdit={vi.fn()} onDelete={vi.fn()} onMediaLoad={vi.fn()} />
    </ul>,
  );
}

describe("MessageItem: avatar del autor", () => {
  it("toma el avatar de la lista de miembros", async () => {
    const { container } = renderItem([luis]);
    await waitFor(() => expect(container.querySelector(".message-avatar img")?.getAttribute("src")).toBe("https://s3.example.com/luis.webp"));
  });

  it("un ex-miembro (no está en la lista) conserva la inicial", async () => {
    const { container } = renderItem([]);
    expect(container.querySelector(".message-avatar")?.textContent).toBe("L");
    expect(container.querySelector(".message-avatar img")).toBeNull();
  });
});
