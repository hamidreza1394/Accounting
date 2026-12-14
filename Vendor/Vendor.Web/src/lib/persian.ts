const PERSIAN_DIGITS = ['۰', '۱', '۲', '۳', '۴', '۵', '۶', '۷', '۸', '۹'] as const;

export function toPersianDigits(value: string | number): string {
  return String(value).replace(/\d/g, digit => PERSIAN_DIGITS[Number(digit)] ?? digit);
}

export function normalizeAsciiDigits(value: string): string {
  return value
    .replace(/[۰-۹]/g, ch => String(ch.charCodeAt(0) - 0x06f0))
    .replace(/[٠-٩]/g, ch => String(ch.charCodeAt(0) - 0x0660));
}

const RESERVED_USERNAMES = new Set([
  'root',
  'system',
  'null',
  'undefined',
  'anonymous',
  'guest',
  'localhost',
  'support-bot',
  'api',
  'auth',
  'bootstrap',
]);

const DISALLOWED_PASSWORD_SUBSTRINGS = [
  'password',
  'passw0rd',
  'qwertyui',
  '12345678',
  '87654321',
  'abcdef12',
  'faranou123',
  'admin1234',
  'letmein',
];

export type UserNameValidation = {
  valid: boolean;
  normalized: string;
  message?: string;
};

export function validateUserNameClient(userName: string): UserNameValidation {
  const trimmed = userName.trim();
  if (trimmed.length < 3) {
    return { valid: false, normalized: trimmed, message: 'نام کاربری باید دست‌کم ۳ نویسه باشد.' };
  }
  if (trimmed.length > 64) {
    return { valid: false, normalized: trimmed, message: 'نام کاربری نباید بیش از ۶۴ نویسه باشد.' };
  }
  if (
    !/^[A-Za-z0-9](?:[A-Za-z0-9._-]{1,62}[A-Za-z0-9])$/.test(trimmed) ||
    trimmed.includes('..') ||
    trimmed.includes('--') ||
    trimmed.includes('__')
  ) {
    return {
      valid: false,
      normalized: trimmed,
      message: 'فقط از حروف انگلیسی، اعداد و نویسه‌های «.»، «-» یا «_» (بدون تکرار متوالی) استفاده کنید.',
    };
  }
  if (RESERVED_USERNAMES.has(trimmed.toLowerCase())) {
    return { valid: false, normalized: trimmed, message: 'این نام کاربری سیستمی و رزروشده است؛ نام دیگری انتخاب کنید.' };
  }
  return { valid: true, normalized: trimmed };
}

export function suggestUserNameFromIdentity(fullName: string, email: string): string {
  let source = '';
  if (email.trim()) {
    const atIndex = email.indexOf('@');
    source = atIndex > 0 ? email.slice(0, atIndex) : email;
  }
  if (!source.trim() && fullName.trim()) {
    source = fullName;
  }

  let out = '';
  let previousSeparator = false;
  for (const ch of source.trim().toLowerCase()) {
    if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) {
      out += ch;
      previousSeparator = false;
    } else if ((ch === '.' || ch === '_' || ch === '-' || ch === ' ') && out.length > 0 && !previousSeparator) {
      out += ch === ' ' ? '.' : ch;
      previousSeparator = true;
    }
  }

  const cleaned = out.replace(/^[._-]+|[._-]+$/g, '').slice(0, 48).replace(/[._-]+$/g, '');
  if (cleaned.length < 3 || RESERVED_USERNAMES.has(cleaned)) {
    return '';
  }
  return cleaned;
}

export type PasswordRequirementItem = {
  key: 'min_length' | 'uppercase' | 'lowercase' | 'digit' | 'symbol' | 'unpredictable';
  label: string;
  met: boolean;
};

export type PasswordStrengthAssessment = {
  isValid: boolean;
  score: 0 | 1 | 2 | 3 | 4 | 5;
  levelLabel: string;
  tone: 'empty' | 'weak' | 'fair' | 'good' | 'strong';
  requirements: PasswordRequirementItem[];
};

function hasRepeatedRun(value: string, threshold: number): boolean {
  let streak = 1;
  for (let i = 1; i < value.length; i++) {
    if (value[i] === value[i - 1]) {
      streak += 1;
      if (streak >= threshold) return true;
    } else {
      streak = 1;
    }
  }
  return false;
}

export function evaluatePasswordClient(
  password: string,
  userName = '',
  email = '',
): PasswordStrengthAssessment {
  const minLength = password.length >= 14 && password.length <= 1024;
  const uppercase = /[A-Z]/.test(password);
  const lowercase = /[a-z]/.test(password);
  const digit = /[0-9]/.test(password);
  const symbol = /[^A-Za-z0-9]/.test(password);
  const uniqueEnough = new Set(password).size >= 4;

  const lower = password.toLowerCase();
  const normalizedUser = userName.trim().toLowerCase();
  const emailLocal = (email.includes('@') ? email.slice(0, email.indexOf('@')) : email).trim().toLowerCase();
  const containsDisallowed = DISALLOWED_PASSWORD_SUBSTRINGS.some(sub => lower.includes(sub));
  const containsIdentity =
    (normalizedUser.length >= 4 && lower.includes(normalizedUser)) ||
    (emailLocal.length >= 4 && lower.includes(emailLocal));
  const unpredictable =
    password.length > 0 &&
    uniqueEnough &&
    !containsDisallowed &&
    !containsIdentity &&
    !hasRepeatedRun(lower, 5);

  const requirements: PasswordRequirementItem[] = [
    { key: 'min_length', label: 'حداقل ۱۴ نویسه (پشتیبانی از عبارت عبور طولانی)', met: minLength },
    { key: 'uppercase', label: 'شامل حروف بزرگ انگلیسی (A–Z)', met: uppercase },
    { key: 'lowercase', label: 'شامل حروف کوچک انگلیسی (a–z)', met: lowercase },
    { key: 'digit', label: 'شامل حداقل یک رقم (0–9)', met: digit },
    { key: 'symbol', label: 'شامل نویسهٔ ویژه مانند # ! @ - $', met: symbol },
    { key: 'unpredictable', label: 'فاقد الگوی تکراری، عبارات رایج یا نام کاربری/ایمیل', met: unpredictable },
  ];

  if (!password) {
    return {
      isValid: false,
      score: 0,
      levelLabel: 'هنوز وارد نشده',
      tone: 'empty',
      requirements,
    };
  }

  const metCount = requirements.filter(item => item.met).length;
  const isValid = metCount === requirements.length;

  if (!unpredictable || password.length < 10 || metCount <= 2) {
    return { isValid: false, score: 1, levelLabel: 'ضعیف — غیرقابل‌پذیرش', tone: 'weak', requirements };
  }
  if (metCount <= 4 || !minLength) {
    return { isValid: false, score: 2, levelLabel: 'نیازمند تکمیل الزامات', tone: 'fair', requirements };
  }
  if (!isValid) {
    return { isValid: false, score: 3, levelLabel: 'نزدیک به استاندارد امنیتی', tone: 'fair', requirements };
  }
  if (password.length >= 18 && new Set(password).size >= 10) {
    return { isValid: true, score: 5, levelLabel: 'بسیار قوی و ممتاز', tone: 'strong', requirements };
  }
  return { isValid: true, score: 4, levelLabel: 'قوی و مورد تأیید', tone: 'good', requirements };
}
