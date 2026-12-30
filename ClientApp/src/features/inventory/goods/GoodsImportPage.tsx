import type { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { ImportPage } from '../storage/ImportPage';
import { checkGoodsImport, goodsErrors, goodsTemplateUrl, importGoods } from './api';

type Props = {
  periodId: string;
  canCreate: boolean;
  onUnauthenticated: (error: UnauthenticatedError) => boolean;
};

/** The goods Excel import on the common import page. */
export function GoodsImportPage({ periodId, canCreate, onUnauthenticated }: Props) {
  if (!canCreate) return <Alert tone="error">شما مجوز ورود کالا را ندارید.</Alert>;
  return (
    <ImportPage
      noun="کالا"
      crumb="انبار ‹ اطلاعات پایه ‹ کالا"
      title="دریافت کالا از Excel"
      columns={['کد گروه', 'واحد', 'عنوان کالا و نتیجهٔ بررسی']}
      maxRows={500}
      templateUrl={goodsTemplateUrl()}
      check={async (content) => (await checkGoodsImport(periodId, content)).map((row) => ({ line: row.line, problem: row.problem, cells: [row.group, row.unit, row.title] }))}
      commit={(content, skip) => importGoods(periodId, content, skip)}
      errors={goodsErrors}
      onUnauthenticated={onUnauthenticated}
    />
  );
}
