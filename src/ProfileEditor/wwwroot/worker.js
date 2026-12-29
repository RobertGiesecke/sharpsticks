// Shows offline.html while SharpSticks doesn't run. That page is all that is kept: the editor itself always comes from
// the app, so that it is never older than the app.

const page = '/offline.html';

async function keep() {
    const answer = await fetch(page, { cache: 'no-store' });
    if (answer.ok) {
        await (await caches.open('sharpsticks')).put(page, answer);
    }
}

async function open(event) {
    try {
        const answer = await fetch(event.request);
        // After an update of the app, this page is the new one too.
        event.waitUntil(keep().catch(() => { }));
        return answer;
    } catch (error) {
        const kept = await caches.match(page);
        if (kept) {
            return kept;
        }

        throw error;
    }
}

addEventListener('install', event => {
    skipWaiting();
    event.waitUntil(keep());
});

// Only opening the page. Everything that it loads goes past here.
addEventListener('fetch', event => {
    if (event.request.mode === 'navigate') {
        event.respondWith(open(event));
    }
});