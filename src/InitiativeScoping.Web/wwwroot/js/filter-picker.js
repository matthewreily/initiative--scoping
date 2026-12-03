document.querySelectorAll('[data-filter-picker]').forEach(picker => {
    const query = picker.querySelector('[data-filter-query]');
    const rows = Array.from(picker.querySelectorAll('[data-filter-name]'));
    const status = picker.querySelector('[data-filter-status]');
    const assignedOnly = picker.querySelector('[data-filter-assigned-only]');
    const assignedCount = picker.querySelector('[data-filter-assigned-count]');
    function updateAssignedCount() {
        if (assignedCount) assignedCount.textContent = `${rows.filter(row => row.querySelector('input[type="checkbox"]')?.checked).length} assigned`;
    }
    function filter() {
        const text = query.value.trim().toLocaleLowerCase();
        let shown = 0;
        rows.forEach(row => {
            const matches = row.dataset.filterExcluded !== 'true' && row.dataset.filterName.toLocaleLowerCase().includes(text)
                && (!assignedOnly?.checked || row.querySelector('input[type="checkbox"]')?.checked);
            row.hidden = !matches;
            row.classList.toggle('d-none', !matches);
            if (matches) shown++;
        });
        status.textContent = `${shown} of ${rows.length} shown`;
    }
    query.addEventListener('input', filter);
    assignedOnly?.addEventListener('change', filter);
    if (assignedCount) rows.forEach(row => row.querySelector('input[type="checkbox"]')?.addEventListener('change', updateAssignedCount));
    updateAssignedCount();
    filter();
});
