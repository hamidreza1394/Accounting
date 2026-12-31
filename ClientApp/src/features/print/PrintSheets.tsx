import { useEffect } from 'react';
import { createPortal } from 'react-dom';
import { PrintPaper, type CardData, type PaperContext } from './PrintPaper';
import { printLines, printPages, type PrintCells, type PrintLayout, type PrintProfile } from './printModel';

/** The sheets sent to the printer: they exist only while the browser's own print dialog is open. */
export function PrintSheets({ profile, layouts, copies, cells, card, context, fromList, onDone }: {
  profile: PrintProfile;
  layouts: readonly PrintLayout[];
  copies: number;
  cells: readonly PrintCells[];
  card: CardData | null;
  context: PaperContext;
  /** The order and headings of a grouped list, while they lead. */
  fromList?: Parameters<typeof printLines>[2];
  onDone: () => void;
}) {
  useEffect(() => {
    window.addEventListener('afterprint', onDone);
    const timer = window.setTimeout(() => window.print(), 50);
    return () => {
      window.clearTimeout(timer);
      window.removeEventListener('afterprint', onDone);
    };
    // One dialog per mount; a new callback must not open it again.
  }, []);

  return createPortal(
    <div className="print-root">
      {Array.from({ length: copies }, (_, copy) =>
        layouts.map((layout) => {
          const printed = printLines(cells, layout.doc, fromList);
          const all = printPages(printed.lines, layout.doc);
          return all.map((rows, i) => (
            <PrintPaper profile={profile} key={`${copy}:${layout.id}:${i}`} doc={layout.doc} context={context} lines={rows} records={printed.records} page={i + 1} pages={all.length} card={card} />
          ));
        }),
      )}
    </div>,
    document.body,
  );
}
