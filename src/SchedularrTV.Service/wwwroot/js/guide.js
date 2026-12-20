const guides = new WeakMap();

export function attach(element, receiver) {
    detach(element);
    let timer, busy = false, disposed = false, lastZoom = -Infinity;
    const channel = element.querySelector?.(".guide-channel");
    let reporting = false, pending = false;
    let lastLeft;
    const report = () => {
        if (disposed) return;
        pending = true;
        if (timer || reporting || busy) return;
        // Keep filling the overscan during long swipes, with at most one report in flight.
        timer = setTimeout(async () => {
            timer = null;
            if (disposed || busy) return;
            pending = false;
            reporting = true;
            lastLeft = element.scrollLeft;
            try {
                await receiver.invokeMethodAsync("ViewportChanged", lastLeft, element.clientWidth,
                    channel?.getBoundingClientRect().width || 200);
            } catch { /* The circuit may have disconnected. */ }
            finally {
                reporting = false;
                if (pending) report();
            }
        }, 60);
    };
    const scroll = () => {
        if (element.scrollLeft !== lastLeft) report();
    };
    const wheel = async event => {
        if (!event.shiftKey && !event.ctrlKey) return;
        event.preventDefault();
        if (busy || disposed || performance.now() - lastZoom < 120) return;
        const delta = Math.abs(event.deltaY) >= Math.abs(event.deltaX) ? event.deltaY : event.deltaX;
        if (!delta) return;
        busy = true;
        lastZoom = performance.now();
        try {
            await receiver.invokeMethodAsync("ZoomAt", delta < 0 ? 1 : -1, element.scrollLeft,
                event.clientX - element.getBoundingClientRect().left);
        } catch { /* The circuit may have disconnected. */ }
        finally {
            busy = false;
            if (pending) report();
        }
    };
    const observer = new ResizeObserver(report);
    observer.observe(element);
    element.addEventListener("scroll", scroll, { passive: true });
    element.addEventListener("wheel", wheel, { passive: false });
    guides.set(element, () => {
        disposed = true;
        clearTimeout(timer);
        observer.disconnect();
        element.removeEventListener("scroll", scroll);
        element.removeEventListener("wheel", wheel);
    });
    report();
}

export function restore(element, left) { element.scrollLeft = left; }
export function detach(element) { guides.get(element)?.(); guides.delete(element); }
