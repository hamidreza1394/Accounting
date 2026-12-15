import * as React from 'react';
import { encode } from 'uqr';
import { Check, Copy, Eye, EyeOff, QrCode, ShieldAlert } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { toPersianDigits } from '@/lib/persian';

const AUTO_HIDE_SECONDS = 15;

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
  const [revealed, setRevealed] = React.useState(false);
  const [secondsLeft, setSecondsLeft] = React.useState(0);
  const [copied, setCopied] = React.useState(false);
  const [copyWarningShown, setCopyWarningShown] = React.useState(false);

  // Reset reveal/copy states whenever the enrollment secret changes. This happens during render, not in
  // an effect: an effect also runs after the first mount and could undo a reveal clicked before it.
  const enrollment = `${sharedKey}\n${authenticatorUri}`;
  const [shownEnrollment, setShownEnrollment] = React.useState(enrollment);
  if (shownEnrollment !== enrollment) {
    setShownEnrollment(enrollment);
    setRevealed(false);
    setSecondsLeft(0);
    setCopied(false);
    setCopyWarningShown(false);
  }

  React.useEffect(() => {
    if (!revealed) {
      setSecondsLeft(0);
      return undefined;
    }

    setSecondsLeft(AUTO_HIDE_SECONDS);
    const intervalId = window.setInterval(() => {
      setSecondsLeft(prev => {
        if (prev <= 1) {
          setRevealed(false);
          return 0;
        }
        return prev - 1;
      });
    }, 1000);

    const handleVisibilityChange = () => {
      if (document.visibilityState !== 'visible') {
        setRevealed(false);
      }
    };
    document.addEventListener('visibilitychange', handleVisibilityChange);

    return () => {
      window.clearInterval(intervalId);
      document.removeEventListener('visibilitychange', handleVisibilityChange);
    };
  }, [revealed]);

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
      setCopyWarningShown(true);
      window.setTimeout(() => setCopied(false), 2500);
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
            اسکن رمزینه فقط در زمان ثبت اولیه دستگاه
          </strong>
          <p className="mt-1 text-xs leading-6 text-slate-600">
            رمزینه را با Google Authenticator، Microsoft Authenticator، 1Password یا Bitwarden اسکن کنید. پس از تأیید، این رمزینه و کلید هرگز مجدداً نمایش داده نمی‌شوند.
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
              کلید ثبت دستی (پیش‌فرض مخفی برای جلوگیری از افشا):
            </span>
            <code
              dir="ltr"
              className="fn-secret-code"
              data-secret-masked={revealed ? 'false' : 'true'}
            >
              {revealed ? sharedKey : '•••• •••• •••• ••••'}
            </code>
            {revealed && secondsLeft > 0 ? (
              <span className="mt-1 block text-[11px] text-amber-700">
                پنهان‌سازی خودکار تا {toPersianDigits(secondsLeft)} ثانیه دیگر
              </span>
            ) : null}
          </div>
          <div className="flex shrink-0 flex-wrap items-center gap-1.5">
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => setRevealed(prev => !prev)}
              aria-label={revealed ? 'مخفی‌سازی کلید احراز هویت' : 'نمایش موقت کلید احراز هویت'}
            >
              {revealed ? <EyeOff className="size-3.5" /> : <Eye className="size-3.5" />}
              <span>{revealed ? 'مخفی‌سازی کلید' : 'نمایش موقت کلید'}</span>
            </Button>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={copyKey}
              aria-label="کپی کلید احراز هویت"
            >
              {copied ? <Check className="size-3.5 text-[#146c43]" /> : <Copy className="size-3.5" />}
              <span>{copied ? 'کپی شد' : 'کپی کلید'}</span>
            </Button>
          </div>
        </div>

        {copyWarningShown ? (
          <p className="flex items-center gap-1.5 text-[11px] text-amber-800" role="status">
            <ShieldAlert className="size-3.5 shrink-0 text-amber-600" aria-hidden="true" />
            <span>
              هشدار امنیتی: کلید در کلیپ‌بورد کپی شد. بلافاصله پس از ثبت در برنامه Authenticator، کلیپ‌بورد خود را پاک کنید.
            </span>
          </p>
        ) : null}
      </div>
    </div>
  );
}
