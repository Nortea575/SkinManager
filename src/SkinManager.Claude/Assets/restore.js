(() => {
  'use strict';
  if (window !== window.top || location.origin !== 'https://claude.ai')
    throw new Error('SkinManager: select the top-level Claude page.');
  const key = Symbol.for('ancimen.skinmanager.claude.v1');
  const state = document[key];
  delete document[key];
  state?.active?.();
  return 'SkinManager: restored';
})()
