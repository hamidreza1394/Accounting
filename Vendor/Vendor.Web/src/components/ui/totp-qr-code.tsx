import * as React from 'react';
import { encode } from 'uqr';
import { Check, Copy, QrCode } from 'lucide-react';
import { Button } from '@/components/ui/button';

type TotpQrCodeProps = {
  authenticatorUri: string;
  sharedKey: string;
  accountLabel?: string | undefined;
};

export function TotpQrCode({
  authenticatorUri,
  sharedKey,
  accountLabel,
}: TotpQrCodeProps) {
  const [copied, setCopied] = React.useState(false);

  const qrVector = React.useMemo(() => {
    if (!authenticatorUri) return null;
    try {
      const encoded = encode(authenticatorUri, {
        ecc: 'M',
        border: 2,
      });
      const commands: string[] = [];
      for (let y = 0; y < encoded.size; y += 1) {
        const row = encoded.data[y];
        if (!row) continue;
        for (let x = 0; x < encoded.size; x += 1) {
          if (row[x]) {
            commands.push(`M${x} ${y}h1v1h-1z`);
          }
        }
      }
      return {
        size: encoded.size,
        pathData: commands.join(''),
      };
    } catch {
      return null;
    }
  }, [authenticatorUri]);

  const copyKey = async () => {
    try {
      await navigator.clipboard.writeText(sharedKey.replace(/\s+/g, ''));
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2200);
    } catch {
      setCopied(false);
    }
  };

  return (
    <div className="fn-qr-card">
      <div className="fn-qr-frame" role="img" aria-label="رمزینه QR برنامه احراز هویت دومرحله‌ای">
        {qrVector ? (
          <div className="fn-qr-svg">
            <svg
              viewBox={`0 0 ${qrVector.size} ${qrVector.size}`}
              width={qrVector.size * 5}
              height={qrVector.size * 5}
              xmlns="http://www.w3.org/2000/svg"
              shapeRendering="crispEdges"
              aria-hidden="true"
            >
              <rect width={qrVector.size} height={qrVector.size} fill="#ffffff" />
              <path d={qrVector.pathData} fill="#0f2742" />
            </svg>
          </div>
        ) : (
          <div className="grid size-40 place-items-center text-slate-400">
            <QrCode className="size-10" />
          </div>
        )}
      </div>

      <div className="min-w-0 flex-1 space-y-2.5">
        <div>
          <strong className="block text-xs font-extrabold text-slate-900">
            اسکن با برنامهٔ احراز هویت (Authenticator)
          </strong>
          <p className="mt-1 text-xs leading-6 text-slate-600">
            رمزینه را با Google Authenticator، Microsoft Authenticator، 1Password یا Bitwarden اسکن کنید. این کلید فقط در حافظهٔ همین نشست نگهداری می‌شود.
          </p>
        </div>

        {accountLabel ? (
          <div className="text-[11px] text-slate-500">
            حساب هدف:{' '}
            <span dir="ltr" className="font-mono font-semibold text-slate-700">
              {accountLabel}
            </span>
          </div>
        ) : null}

        <div className="fn-secret-box">
          <div className="min-w-0 flex-1">
            <span className="block text-[11px] font-semibold text-slate-500">
              کلید ثبت دستی (در صورت عدم امکان اسکن):
            </span>
            <code dir="ltr" className="fn-secret-code">
              {sharedKey}
            </code>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={copyKey}
            aria-label="کپی کلید احراز هویت"
            className="shrink-0"
          >
            {copied ? <Check className="size-3.5 text-[#146c43]" /> : <Copy className="size-3.5" />}
            <span>{copied ? 'کپی شد' : 'کپی کلید'}</span>
          </Button>
        </div>
      </div>
    </div>
  );
}
