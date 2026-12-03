export function scrollToBottom(element, force = false) {
    if (!element) {
        return;
    }

    // Only auto-scroll if forced (initial load / user sent a message) or user is already near the bottom
    const distanceFromBottom = element.scrollHeight - element.scrollTop - element.clientHeight;
    if (force || distanceFromBottom < 120) {
        element.scrollTop = element.scrollHeight;
    }
}

export function attachEnterToSend(textarea, dotNetRef) {
    if (!textarea) {
        return;
    }

    textarea.addEventListener("keydown", (e) => {
        if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            dotNetRef.invokeMethodAsync("SubmitFromEnter");
        }
    });
}
