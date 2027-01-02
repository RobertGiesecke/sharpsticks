// What the window around the page needs, before the page itself is there.

// The title bar of the installed editor has the color of the page's header, also with a theme that was chosen by hand.
function sharpsticksTheme(theme) {
    for (const meta of document.querySelectorAll('meta[name="theme-color"]')) {
        meta.content = meta.dataset[theme] ?? meta.dataset.own;
    }
}

sharpsticksTheme(localStorage.getItem('sharpsticks.theme'));

// The browser asks before the page goes away. Only while the page has changes that the app doesn't have.
function sharpsticksAsk(event) {
    event.preventDefault();
}

function sharpsticksAsksBeforeLeaving(asks) {
    if (asks) {
        addEventListener('beforeunload', sharpsticksAsk);
    } else {
        removeEventListener('beforeunload', sharpsticksAsk);
    }
}

// Whether the app runs, see HostConnection. The answer never comes from a cache, and worker.js lets this pass. Another program could
// have the port by now, so the answer has to be ours.
async function sharpsticksAnswers() {
    try {
        const answer = await fetch('/manifest.webmanifest', { cache: 'no-store', signal: AbortSignal.timeout(10000) });
        return answer.ok && (await answer.json()).name === 'SharpSticks';
    } catch {
        return false;
    }
}

// Shows a page of ours while the app doesn't run. An address that is only for this run of the app has no worker, see EditorServer.
navigator.serviceWorker?.register('worker.js', { updateViaCache: 'none' }).catch(() => { });

// A link that the browser gives to the installed editor comes here if the editor is open already. It then goes where the
// link leads, as if the link had been opened. Browsers without this open links as always.
{
    const openedWith = location.href;
    const last = 'sharpsticks.launch';
    const isReload = performance.getEntriesByType('navigation')[0]?.type === 'reload';
    let isFirst = true;
    window.launchQueue?.setConsumer(({ targetURL }) => {
        // The link that has opened this window comes too, and once more after each reload. It was followed already, and its key may be an old one by now.
        const isOld = isFirst && performance.now() < 10000 && (targetURL === openedWith || isReload && targetURL === sessionStorage.getItem(last));
        isFirst = false;
        if (!targetURL) {
            return;
        }

        sessionStorage.setItem(last, targetURL);
        const url = new URL(targetURL);
        if (!isOld && url.origin === location.origin && url.hash.length > 1) {
            location.hash = url.hash;
        }
    });
}
