import { Button } from '@/components/ui/button';
import { InlineAlert } from '@/components/ui/form-primitives';
import type { DatabaseFailureInfo } from './failureInfo';

type DatabaseFailurePanelProps = {
  info: DatabaseFailureInfo;
  onOpenWizard: () => void;
};

/**
 * Persian RTL panel for real DB/schema failures on the sign-in screen (lazy chunk).
 * Displays only curated catalog fields plus stable code and correlation id — never SQL messages or CS.
 */
export function DatabaseFailurePanel({ info, onOpenWizard }: DatabaseFailurePanelProps) {
  return (
    <div dir="rtl" className="space-y-2">
      <InlineAlert variant="error" title="دیتابیس یا اتصال آن آماده نیست">
        <div className="space-y-2">
          <p>{info.userMessage}</p>
          <p>{info.suggestedAction}</p>
          <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs">
            <span>
              کد وضعیت: <code dir="ltr" className="font-mono">{info.code}</code>
            </span>
            {info.correlationId ? (
              <span>
                کد پیگیری: <code dir="ltr" className="font-mono">{info.correlationId}</code>
              </span>
            ) : null}
          </div>
        </div>
      </InlineAlert>
      <Button type="button" variant="secondary" className="w-full" onClick={onOpenWizard}>
        باز کردن ویزارد بازیابی اتصال دیتابیس
      </Button>
    </div>
  );
}
