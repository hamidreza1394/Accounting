import { downloadCsv, toCsv } from '../storage/listModel';
import { requestPrint } from '../../print/printModel';
import { goodsRoute } from './api';

/** Excel (CSV) and print of the rows now shown. Printing opens the one print window, which reads what is saved. */
export function ReportButtons({ kind, name, header, rows, onOpen, unsaved }: {
  kind: 'goods-relations' | 'goods-currencies';
  name: string;
  header: readonly string[];
  rows: readonly { id: string; cells: readonly string[] }[];
  /** Opens the print window beside the form, which keeps what is not saved yet. */
  onOpen: (path: string) => void;
  unsaved?: boolean | undefined;
}) {
  return (
    <>
      <button type="button" className="btn" disabled={rows.length === 0} onClick={() => downloadCsv(`${name}.csv`, toCsv(header, rows.map((row) => row.cells)))}>
        خروجی Excel
      </button>
      <button type="button" className="btn" disabled={rows.length === 0 || unsaved} title={unsaved ? 'برای چاپ ابتدا ذخیره کنید' : undefined} onClick={() => {
        requestPrint({ kind, ids: rows.map((row) => row.id), layoutId: null, recordId: null });
        onOpen(`${goodsRoute}/${kind.slice('goods-'.length)}-print`);
      }}>
        چاپ
      </button>
    </>
  );
}
