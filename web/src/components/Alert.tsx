export function Alert({ message }: { message: string | null | undefined }) {
  if (!message) return null;
  return <p className="alert" role="alert">{message}</p>;
}
