// Native modal dialogs provide focus containment, Escape dismissal, and focus restoration.
export function show(dialog) {
    if (!dialog.open) dialog.showModal();
}

export function close(dialog) {
    dialog.close();
}

// Route Escape through the close button so the owner can release uploaded files.
export function showWithCancel(dialog) {
    dialog.addEventListener("cancel", event => {
        event.preventDefault();
        dialog.querySelector(".modal-head button").click();
    });
    show(dialog);
}
