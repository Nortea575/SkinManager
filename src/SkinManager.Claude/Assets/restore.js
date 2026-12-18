(() => {
  'use strict';
  if (window !== window.top || location.origin !== 'https://claude.ai')
    throw new Error('SkinManager: select the top-level Claude page.');
  document[Symbol.for('ancimen.skinmanager.claude.pick')]?.();
  const key = Symbol.for('ancimen.skinmanager.claude.v1');
  const state = document[key];
  delete document[key];
  state?.cancel?.();
  state?.active?.();
  return 'SkinManager: restored';
})()
