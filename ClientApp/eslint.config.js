import js from '@eslint/js';

export default [
  {
    files: ['**/*.{js,jsx,ts,tsx}'],
    ...js.configs.recommended,
  },
  {
    ignores: ['dist', 'node_modules', 'Server', 'build', '*.config.js'],
  },
];
