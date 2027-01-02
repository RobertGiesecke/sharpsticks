// The sounds of macros, which the app keeps beside the profiles.
import { headers } from './pictures.js';

const address = (name) => `sounds/${encodeURIComponent(name)}`;

/** The bytes of a sound, for a profile that takes it along. Null if the app doesn't have it. */
export async function bytes(name) {
    try {
        const reply = await fetch(address(name), { headers: headers() });
        return reply.ok ? new Uint8Array(await reply.arrayBuffer()) : null;
    } catch {
        return null;
    }
}

/** Stores a sound. What the app calls it, or why it doesn't take it. */
export async function store(name, content) {
    try {
        const reply = await fetch(address(name), { method: 'POST', headers: headers(), body: content });
        return reply.ok ? await reply.json() : { message: 'The app doesn’t take this sound.' };
    } catch {
        return { message: 'The app can’t be reached.' };
    }
}

let playing;

/** Plays a sound here, in place of the one before. Why it can't be heard, or null if it can. */
export async function hear(name, volume) {
    playing?.pause();
    const content = await bytes(name);
    if (!content) {
        return 'This sound isn’t on this PC.';
    }

    const url = URL.createObjectURL(new Blob([content]));
    const sound = new Audio(url);
    playing = sound;
    sound.volume = volume;
    sound.onended = sound.onpause = () => URL.revokeObjectURL(url);
    try {
        await sound.play();
        return null;
    } catch {
        return 'The browser can’t play this sound.';
    }
}
