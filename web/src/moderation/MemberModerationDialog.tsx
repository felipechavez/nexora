import { bansApi, membersApi } from "../api/client";
import type { Member } from "../api/types";
import { ConfirmDialog } from "../components/Dialogs";
import { moderationErrorText } from "./errors";

export interface MemberModerationAction {
  kind: "kick" | "ban";
  member: Member;
}

/** Confirmación de expulsar o vetar a un miembro; la usan los ajustes y la lista de miembros del servidor. */
export function MemberModerationDialog({ serverId, action, onDone, onClose }: {
  serverId: string;
  action: MemberModerationAction;
  /** La API aceptó la acción (el miembro ya no está en el servidor). */
  onDone: (action: MemberModerationAction) => void;
  onClose: () => void;
}) {
  const { kind, member } = action;
  const ban = kind === "ban";
  return (
    <ConfirmDialog
      title={ban ? "Vetar miembro" : "Expulsar miembro"}
      message={
        ban
          ? `¿Seguro que quieres vetar a ${member.displayName}? Saldrá del servidor y no podrá volver con una invitación hasta que levantes el veto.`
          : `¿Seguro que quieres expulsar a ${member.displayName}?`
      }
      confirmLabel={ban ? "Vetar" : "Expulsar"}
      describeError={moderationErrorText}
      onClose={onClose}
      onConfirm={async () => {
        await (ban ? bansApi.ban(serverId, member.userId) : membersApi.kick(serverId, member.userId));
        onDone(action);
      }}
    />
  );
}
