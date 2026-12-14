import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';

export function ReferenceListsError({ onRetry }: { onRetry: () => void }) {
  return (
    <div className="space-y-2">
      <Alert tone="error">بارگیری فهرست ارز، Incoterm یا روش پرداخت ناموفق بود.</Alert>
      <Button type="button" variant="outline" onClick={onRetry}>
        بارگیری دوبارهٔ فهرست‌ها
      </Button>
    </div>
  );
}
