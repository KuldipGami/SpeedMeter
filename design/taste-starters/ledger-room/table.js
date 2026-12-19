document.querySelectorAll('.ts-ledger-room > .work').forEach(area => {
  area.addEventListener('focusin', event => {
    if (event.target.closest('td')) {
      event.target.scrollIntoView({block:'nearest', inline:'nearest', behavior:'instant'});
    }
  });
});
