import { CircleCheck, CirclePause, CircleSlash } from 'lucide-react';
import { cn } from '@/lib/utils';
import { statusLabel, type CenterStatus } from './api';

const look = {
  active: { icon: CircleCheck, className: 'text-success' },
  suspended: { icon: CirclePause, className: 'text-warning' },
  inactive: { icon: CircleSlash, className: 'text-sub' },
} as const;

/** Status as icon and word, so it never depends on colour alone. */
export function StatusMark({ status }: { status: CenterStatus }) {
  const { icon: Icon, className } = look[status];
  return (
    <span className={cn('inline-flex items-center gap-1.5 whitespace-nowrap font-semibold', className)}>
      <Icon aria-hidden="true" size={15} />
      {statusLabel[status]}
    </span>
  );
}
