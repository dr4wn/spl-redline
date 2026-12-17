// live filter for the product list; without script the form submits on enter and the server hides rows
const input = document.getElementById("q");
const rows = [...document.querySelectorAll("tr[data-filter]")];
const empty = document.getElementById("no-match");
const status = document.getElementById("filter-status");

input?.addEventListener("input", () => {
    const q = input.value.trim().toLowerCase();
    let shown = 0;
    for (const row of rows) {
        row.hidden = q !== "" && !row.dataset.filter.includes(q);
        if (!row.hidden) shown++;
    }
    empty.hidden = shown > 0;
    status.textContent = `${shown} of ${rows.length} products`;
    const url = new URL(location.href);
    if (q) url.searchParams.set("q", input.value.trim()); else url.searchParams.delete("q");
    history.replaceState(null, "", url);
});
