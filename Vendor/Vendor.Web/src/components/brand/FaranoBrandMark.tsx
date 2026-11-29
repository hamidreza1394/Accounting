import { Building2, FileKey, KeyRound, ShieldCheck } from 'lucide-react';
import { cn } from 'cn';

type FaranoBrandMarkProps = {
  size?: 'sm' | 'md' | 'lg';
  className?: string;
};

export function FaranoBrandMark({ size = 'md', className }: FaranoBrandMarkProps) {
  const sizeClass =
    size === 'sm'
      ? 'size-10 rounded-xl p-1.5'
      : size === 'lg'
        ? 'size-14 rounded-2xl p-2.5'
        : 'size-12 rounded-xl p-2';

  return (
    <div
      className={cn(
        'fn-brand-tile inline-flex shrink-0 items-center justify-center border border-white/25 bg-gradient-to-br from-white to-slate-100 shadow-sm',
        sizeClass,
        className,
      )}
      aria-hidden="true"
    >
      <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 765 930" className="size-full">
        <path
          fill="#04304F"
          fillRule="evenodd"
          d="M17 784C15 782 14 211 16 183C22 98 81 31 165 14L176 12L449 11C711 11 721 11 722 13C724 15 720 21 697 54C693 60 686 70 680 78C639 137 629 147 606 155C601 156 592 157 404 157C184 158 205 157 192 165C181 172 174 182 171 196C169 203 169 207 169 415L169 626L159 634C150 641 136 654 106 679C73 707 43 743 27 773C20 786 19 787 17 784Z"
        />
        <path
          fill="#05576B"
          fillRule="evenodd"
          d="M118 918C117 918 116 918 116 917C82 912 31 870 22 839C10 798 64 728 143 679C146 678 150 675 153 674C158 670 168 665 173 662C175 661 177 659 178 658C185 654 240 626 241 627C241 627 242 627 243 626C244 625 245 624 246 624C247 624 252 621 257 619C262 616 269 613 272 611C276 610 281 607 284 606C287 604 290 603 290 603C291 603 293 602 294 601C295 600 307 594 319 588C331 582 344 576 346 574C349 572 352 571 352 572C352 572 354 571 355 570C356 569 364 565 371 561C378 557 389 551 394 548C405 543 425 531 433 526C435 524 445 519 454 513C472 502 509 477 529 463C558 442 602 406 613 395L618 389L615 388C614 387 611 386 610 386C609 385 604 383 599 381C594 379 585 375 579 372C557 363 557 363 598 348C604 345 611 342 612 342C613 341 625 337 638 332C650 326 671 318 684 313C759 282 753 283 748 301C746 307 744 317 742 324C740 330 737 343 734 354C728 375 727 379 713 434C704 470 704 471 700 474L696 477L694 475C692 472 687 463 687 461C687 461 686 460 685 458C684 457 681 452 677 446C674 440 669 432 667 428L663 421L649 434C632 451 609 472 609 472C609 471 603 476 597 482C567 510 513 552 468 583C451 596 430 610 425 613C422 615 414 620 406 626C398 631 382 641 370 648C359 655 347 663 344 665C341 667 332 672 325 677C233 732 211 748 177 782C150 809 132 835 127 854C126 854 126 856 125 857C124 858 124 859 124 860C125 860 125 861 124 862C123 862 123 863 123 864C124 864 124 865 123 865C121 867 121 894 122 905C123 914 121 921 118 918ZM188 518C186 516 186 509 186 423L186 330L191 319C201 293 223 278 260 273C294 269 604 272 599 276C599 277 598 278 598 278C598 279 589 290 576 304C574 307 567 315 560 322C508 381 495 395 485 400C472 406 471 406 396 406C287 406 295 404 262 440C254 450 241 464 234 472C227 480 220 486 220 486C219 486 219 487 218 488C218 490 190 520 190 520C189 520 189 519 188 518Z"
        />
        <path
          fill="#C99A3E"
          fillRule="evenodd"
          d="M267 898C265 896 265 890 265 826L266 756L271 752C274 750 283 745 290 740C304 733 345 708 361 698C375 689 374 678 374 796C374 892 374 897 372 898C369 901 269 901 267 898ZM405 897C403 895 403 894 403 782L403 669L405 667C406 666 413 662 420 658C444 643 478 622 493 612C506 603 505 586 505 753C505 891 505 897 503 898C502 900 497 900 454 900L407 900L405 897ZM543 898C541 896 541 886 541 734L541 571L544 568C546 567 554 560 562 554C579 541 612 515 628 501C644 487 642 464 642 680L642 864L628 878C604 900 605 900 570 900C546 900 544 900 543 898Z"
        />
      </svg>
    </div>
  );
}

export function FaranoControlPlaneGraphic() {
  return (
    <div className="fn-arch-card" aria-hidden="true">
      <div className="fn-arch-header">
        <span className="fn-arch-pill">
          <span className="fn-arch-dot" />
          معماری ایزوله فروشنده
        </span>
        <span className="fn-arch-code" dir="ltr">
          ECDSA P-256 · MFA
        </span>
      </div>

      <div className="fn-arch-grid">
        <div className="fn-arch-node">
          <div className="fn-arch-icon">
            <Building2 className="size-4" />
          </div>
          <div className="min-w-0">
            <strong>مشتریان و نصب‌ها</strong>
            <small>جداسازی کامل از دیتابیس عملیاتی مشتری</small>
          </div>
        </div>

        <div className="fn-arch-node">
          <div className="fn-arch-icon">
            <FileKey className="size-4" />
          </div>
          <div className="min-w-0">
            <strong>لایسنس و Provisioning امضاشده</strong>
            <small>کنترل ظرفیت، قرارداد و بسته‌های آفلاین</small>
          </div>
        </div>

        <div className="fn-arch-node">
          <div className="fn-arch-icon">
            <KeyRound className="size-4" />
          </div>
          <div className="min-w-0">
            <strong>حفاظت چندلایه و دفتر ممیزی</strong>
            <small>احراز هویت TOTP / Passkey و زنجیرهٔ هش</small>
          </div>
        </div>
      </div>

      <div className="fn-arch-footer">
        <ShieldCheck className="size-4 text-[#e5b962]" />
        <span>نشست‌های کوتاه‌مدت کوکی‌محور با حفاظت ضدجعل درخواست (CSRF)</span>
      </div>
    </div>
  );
}
