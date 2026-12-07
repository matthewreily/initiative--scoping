const mergeForm = document.querySelector('[data-catalog-merge]');
if (mergeForm) {
    const target = mergeForm.querySelector('[data-merge-target]');
    const sources = Array.from(mergeForm.querySelectorAll('[data-merge-source]'));
    function updateChoices() {
        const checked = sources.filter(x => x.checked);
        const targetKind = target?.selectedOptions[0]?.dataset.kind;
        sources.forEach(source => {
            source.disabled = source.dataset.protected === 'true' || source.value === target?.value ||
                (!!targetKind && source.dataset.kind !== targetKind) ||
                checked.some(x => x.dataset.kind !== source.dataset.kind);
        });
        Array.from(target?.options ?? []).forEach(option => {
            option.disabled = checked.some(x => x.value === option.value ||
                (!!option.dataset.kind && x.dataset.kind !== option.dataset.kind));
        });
    }
    target?.addEventListener('change', updateChoices);
    sources.forEach(x => x.addEventListener('change', updateChoices));
    updateChoices();
    const locationTarget = mergeForm.querySelector('#target-location');
    const locationSources = Array.from(mergeForm.querySelectorAll('[data-merge-location-source]'));
    function updateLocations() {
        locationSources.forEach(source => {
            const same = source.value.trim().toUpperCase() === locationTarget.value.trim().toUpperCase();
            source.disabled = same;
            if (same) source.checked = false;
        });
    }
    locationTarget?.addEventListener('input', updateLocations);
    if (locationTarget) updateLocations();
}
const rateCount = document.querySelector('#merge-rate-repointed');
if (rateCount) {
    function updateRateCount() {
        const selected = Array.from(document.querySelectorAll('[data-rate-conflict] input:checked'));
        rateCount.textContent = Number(rateCount.dataset.baseRepoints) +
            selected.reduce((total, input) => total + Number(input.dataset.repoints), 0);
    }
    document.querySelectorAll('[data-rate-conflict] input').forEach(input => input.addEventListener('change', updateRateCount));
    updateRateCount();
}
