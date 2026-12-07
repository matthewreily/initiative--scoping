(() => {
    const rows = Array.from(document.querySelectorAll('[data-person-pod]'));
    const status = document.querySelector('[data-pod-membership-total]');
    const name = document.getElementById('DisplayName');
    function update() {
        let hundredths = 0;
        let valid = true;
        rows.forEach(row => {
            const checked = row.querySelector('[name="PodIds"]').checked;
            const input = row.querySelector('input[type="number"]');
            row.querySelector('[data-pod-percent]').hidden = !checked;
            input.disabled = !checked;
            if (!checked) return;
            const value = input.valueAsNumber;
            if (!Number.isFinite(value)) valid = false;
            else hundredths += Math.round(value * 100);
        });
        const total = hundredths / 100;
        const warning = valid && total > 100;
        status.className = `${warning ? 'alert alert-warning' : 'small text-muted'} text-break`;
        status.textContent = valid
            ? `${warning && name.value.trim() ? name.value.trim() + ': ' : ''}${total}% total membership across pods${warning ? ' (over 100%)' : ''}.`
            : 'Enter a valid membership % for each checked pod to calculate the total.';
    }
    rows.forEach(row => {
        row.querySelector('[name="PodIds"]').addEventListener('change', update);
        row.querySelector('input[type="number"]').addEventListener('input', update);
    });
    name.addEventListener('input', update);
    update();
})();
