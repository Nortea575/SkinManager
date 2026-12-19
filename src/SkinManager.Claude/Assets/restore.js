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
  // Also stop automatic restoration when the page has reloaded or a legacy loader is active.
  try { localStorage.removeItem('ancimen.skinmanager.claude.last.v1'); } catch { }
  if (!document.querySelector('[data-sm-claude-restored="v14"]')) {
    const session = Array.from(crypto.getRandomValues(new Uint8Array(8)), n => n.toString(16).padStart(2, '0')).join('');
    const receipt = document.createElement('span');
    receipt.id = `sm-claude-receipt-v14-${session}-1-restored-none`;
    receipt.setAttribute('role', 'group');
    receipt.setAttribute('aria-label', 'SkinManager');
    receipt.textContent = 'SkinManager';
    receipt.dataset.smClaudeRestored = 'v14';
    receipt.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1px;overflow:hidden;opacity:0;pointer-events:none;user-select:none';
    document.body.append(receipt);
  }
  return 'SkinManager: restored';
})()
