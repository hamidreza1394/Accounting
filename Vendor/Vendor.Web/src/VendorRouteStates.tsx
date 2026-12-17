import { AlertCircle, Compass, ShieldAlert } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader } from '@/components/ui/card';

type RouteNoticeProps = {
  /** Returns the operator to a page the session may open. */
  onBackToOverview: () => void;
};

/** Unknown deep link: a real page with a way back, never a blank shell. */
export function VendorRouteNotFound({ onBackToOverview }: RouteNoticeProps) {
  return (
    <Card dir="rtl" role="region" aria-labelledby="vendor-route-not-found">
      <CardHeader>
        <h1 id="vendor-route-not-found" className="inline-flex items-center gap-2 text-base leading-snug font-medium">
          <Compass className="text-muted-foreground" size={20} aria-hidden />
          صفحه یافت نشد
        </h1>
        <CardDescription>
          نشانی واردشده به هیچ صفحه‌ای از مرکز کنترل فروشنده اشاره نمی‌کند. ممکن است نشانی ناقص یا
          قدیمی باشد؛ از منوی کناری یا دکمهٔ زیر ادامه دهید.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <Button type="button" onClick={onBackToOverview}>
          بازگشت به نمای کلی
        </Button>
      </CardContent>
    </Card>
  );
}

/**
 * The session opened a page it may not use (bookmark, typed URL, or a permission revoked since the
 * link was copied). The Vendor API enforces the same rule server-side; this only prevents the shell
 * from rendering a page whose data an operator cannot load.
 */
export function VendorRouteAccessDenied({
  onBackToOverview,
  missingPermissions = [],
}: RouteNoticeProps & {
  /** Server permission identifiers the session lacks for this page (never rendered as labels). */
  missingPermissions?: readonly string[];
}) {
  return (
    <Card dir="rtl" role="region" aria-labelledby="vendor-route-denied">
      <CardHeader>
        <h1 id="vendor-route-denied" className="inline-flex items-center gap-2 text-base leading-snug font-medium">
          <ShieldAlert className="text-amber-600" size={20} aria-hidden />
          دسترسی به این صفحه مجاز نیست
        </h1>
        <CardDescription>
          نشست فعلی مجوز لازم برای این بخش را ندارد. اگر این دسترسی لازم است، از مدیر مرکزی درخواست
          کنید و سپس دوباره وارد شوید.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3">
        {missingPermissions.length > 0 ? (
          <div className="rounded-md border border-border bg-muted/50 p-3 text-xs leading-6 text-muted-foreground">
            <p className="font-semibold text-foreground">مجوز(های) لازم برای این صفحه:</p>
            <ul className="mt-1 flex flex-wrap gap-2" dir="ltr">
              {missingPermissions.map(permission => (
                <li key={permission} className="rounded bg-background px-2 py-0.5 font-mono text-[11px]">
                  {permission}
                </li>
              ))}
            </ul>
          </div>
        ) : null}
        <Button type="button" onClick={onBackToOverview}>
          بازگشت به نمای کلی
        </Button>
      </CardContent>
    </Card>
  );
}

/** A profile/setup URL without its customer id: an incomplete link, reported honestly. */
export function VendorRouteIncompleteTarget({ onBackToOverview }: RouteNoticeProps) {
  return (
    <Card dir="rtl" role="region" aria-labelledby="vendor-route-incomplete">
      <CardHeader>
        <h1 id="vendor-route-incomplete" className="inline-flex items-center gap-2 text-base leading-snug font-medium">
          <AlertCircle className="text-amber-600" size={20} aria-hidden />
          نشانی صفحه ناقص است
        </h1>
        <CardDescription>
          این صفحه به یک مشتری مشخص اشاره نمی‌کند. مشتری را از فهرست «مشتریان تجاری» انتخاب و از همان
         ‌جا پرونده یا راه‌اندازی را باز کنید.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <Button type="button" onClick={onBackToOverview}>
          بازگشت به نمای کلی
        </Button>
      </CardContent>
    </Card>
  );
}
