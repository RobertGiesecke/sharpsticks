// Sends the file of an extension to the app: a browser doesn't say where a file is that was chosen or dropped.
import { headers } from './pictures.js';

/** What the app calls it until it is taken, or a message if it doesn't take it. */
export async function send(content) {
    try {
        const reply = await fetch('packages', { method: 'POST', headers: headers(), body: content });
        return reply.ok || reply.status === 422 ? await reply.json() : { message: 'SharpSticks didn’t take the file. Reload this page and try again.' };
    } catch {
        return { message: 'SharpSticks can’t be reached.' };
    }
}