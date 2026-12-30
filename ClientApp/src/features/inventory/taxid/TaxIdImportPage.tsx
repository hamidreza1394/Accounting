import type { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { ImportPage } from '../storage/ImportPage';
import { checkTaxIdImport, importTaxIds, taxIdErrors, taxIdTemplateUrl } from './api';

type Props = {
  periodId: string;
  canCreate: boolean;
  onUnauthenticated: (error: UnauthenticatedError) => boolean;
};

/** The tax ID Excel import on the common import page. */
export function TaxIdImportPage({ periodId, canCreate, onUnauthenticated }: Props) {
  if (!canCreate) return <Alert tone="error">شما مجوز ورود شناسهٔ مالیاتی را ندارید.</Alert>;
  return (
    <ImportPage
      noun="شناسه"
      crumb="انبار ‹ اطلاعات پایه ‹ شناسه مالیاتی"
      title="دریافت شناسه مالیاتی از Excel"
      columns={['شناسه', 'نوع', 'نام کالا و خدمات و نتیجهٔ بررسی']}
      maxRows={500}
      templateUrl={taxIdTemplateUrl()}
      check={(content) => checkTaxIdImport(periodId, content)}
      commit={(content, skip) => importTaxIds(periodId, content, skip)}
      errors={taxIdErrors}
      onUnauthenticated={onUnauthenticated}
    />
  );
}
