/**
 * Support reference for a contract error response: the server-generated 32-hex correlation id,
 * shown next to the Persian error text so the operator can hand it to support. Never a secret.
 */
export function CorrelationReference({ correlationId }: { correlationId: string }) {
  return (
    <span dir="ltr" className="mt-1 block text-xs font-mono text-muted-foreground">
      شناسهٔ پیگیری: {correlationId}
    </span>
  );
}
