// What the pictures of devices need from the browser and C# can't do there: scaling a photo down on a canvas, and
// taking a file that was dropped, pasted or chosen. Zones, and everything else, are in PicturesPane.razor.

// The address of each picture that was loaded, by its file name. A name stands for its content, so it never changes.
const urls = new Map();

// The app wants the token for the pictures as for everything else. In a header, so that it is in no address.
export const headers = () => ({ Authorization: `Bearer ${localStorage.getItem('sharpsticks.token') ?? ''}` });

/** The address to show a picture with. Null if the app doesn't have it, and empty if it can't be asked now. */
export async function show(name) {
    if (!urls.has(name)) {
        urls.set(name, fetch(`pictures/${name}`, { headers: headers() })
            .then(async (reply) => reply.ok ? URL.createObjectURL(await reply.blob()) : reply.status === 404 ? null : '')
            .catch(() => ''));
    }

    const url = await urls.get(name);
    if (!url) {
        // The next one who asks tries again.
        urls.delete(name);
    }

    return url;
}

/** The bytes of a picture, for a profile that takes it along. Null if the app doesn't have it. */
export async function bytes(name) {
    try {
        const reply = await fetch(`pictures/${name}`, { headers: headers() });
        return reply.ok ? new Uint8Array(await reply.arrayBuffer()) : null;
    } catch {
        return null;
    }
}

/** Stores a picture that came with a profile, as it is. What the app calls it, or null if it doesn't take it. */
export async function store(content) {
    try {
        const reply = await fetch('pictures', { method: 'POST', headers: headers(), body: content });
        return reply.ok ? (await reply.json()).file : null;
    } catch {
        return null;
    }
}

/** Gives the user a file. An address with all of it in it, as for a script, is too long for one with pictures. */
export function download(name, content) {
    const url = URL.createObjectURL(new Blob([content], { type: 'application/json' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
}

/** What a picture shows, as its pixels. */
async function pixels(name, side) {
    const url = await show(name);
    if (!url) {
        return null;
    }

    // The page may show the address of a picture, but not fetch it.
    const bitmap = new Image();
    bitmap.src = url;
    await bitmap.decode();
    const scale = Math.min(1, side / Math.max(bitmap.width, bitmap.height));
    const canvas = new OffscreenCanvas(Math.max(1, Math.round(bitmap.width * scale)), Math.max(1, Math.round(bitmap.height * scale)));
    const context = canvas.getContext('2d', { willReadFrequently: true });
    context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    return { canvas, context, image: context.getImageData(0, 0, canvas.width, canvas.height) };
}

/** Whether something behind the device could be seen: a good part of the picture is transparent. */
export async function isClear(name) {
    const { image } = await pixels(name, 100) ?? {};
    let clear = 0;
    for (let at = 3; at < (image?.data.length ?? 0); at += 4) {
        clear += image.data[at] < 16 ? 1 : 0;
    }

    return !!image && clear > image.data.length / 4 * 0.03;
}

/**
 * Stores a picture once more, without what is of the color of its edge and connected to that. A pixel at the edge of the device
 * is a mix of both: it gets the color of the device beside it, and is as transparent as it had of the background.
 */
export async function clear(name, maxBytes) {
    const { canvas, context, image } = await pixels(name, Infinity) ?? {};
    if (!canvas) {
        return { message: 'The picture isn’t here, so nothing can be removed from it.' };
    }

    const { width, height } = canvas;
    const { data } = image;
    const near = 14;
    const edge = [];
    for (let x = 0; x < width; x++) {
        edge.push(x, (height - 1) * width + x);
    }

    for (let y = 0; y < height; y++) {
        edge.push(y * width, y * width + width - 1);
    }

    const middle = (part) => edge.map((at) => data[at * 4 + part]).sort((a, b) => a - b)[edge.length >> 1];
    const back = [middle(0), middle(1), middle(2)];
    const isBack = (at) => Math.max(Math.abs(data[at * 4] - back[0]), Math.abs(data[at * 4 + 1] - back[1]), Math.abs(data[at * 4 + 2] - back[2])) <= near;
    if (edge.filter(isBack).length < edge.length * 0.5) {
        return { message: 'The background of this picture isn’t of one color, so it can’t be removed.' };
    }

    // 1 for the background, and 2 and 3 for the pixels next to it.
    const kind = new Uint8Array(width * height);
    let next = edge.filter((at) => isBack(at) && !kind[at] && (kind[at] = 1));
    while (next.length > 0) {
        const at = next.pop();
        const x = at % width;
        for (const beside of [x > 0 ? at - 1 : -1, x < width - 1 ? at + 1 : -1, at - width, at + width]) {
            if (beside >= 0 && beside < kind.length && !kind[beside] && isBack(beside)) {
                kind[beside] = 1;
                next.push(beside);
            }
        }
    }

    for (const ring of [2, 3]) {
        for (let at = 0; at < kind.length; at++) {
            const x = at % width;
            if (!kind[at] && [x > 0 ? at - 1 : -1, x < width - 1 ? at + 1 : -1, at - width, at + width].some((beside) => beside >= 0 && beside < kind.length && kind[beside] === ring - 1)) {
                kind[at] = ring;
            }
        }
    }

    const source = data.slice();
    for (let at = 0; at < kind.length; at++) {
        if (kind[at] === 1) {
            data[at * 4 + 3] = 0;
        } else if (kind[at]) {
            // The device beside it: the mean of the pixels around that aren't mixed.
            const own = [0, 0, 0];
            let count = 0;
            const [x, y] = [at % width, Math.floor(at / width)];
            for (let row = Math.max(0, y - 3); row <= Math.min(height - 1, y + 3); row++) {
                for (let column = Math.max(0, x - 3); column <= Math.min(width - 1, x + 3); column++) {
                    const other = row * width + column;
                    if (!kind[other]) {
                        count++;
                        for (let part = 0; part < 3; part++) {
                            own[part] += source[other * 4 + part];
                        }
                    }
                }
            }

            if (count > 0) {
                const way = own.map((sum, part) => sum / count - back[part]);
                const length = way.reduce((sum, value) => sum + value * value, 0);
                const share = length < 900 ? 1 : way.reduce((sum, value, part) => sum + value * (source[at * 4 + part] - back[part]), 0) / length;
                if (share < 0.95) {
                    for (let part = 0; part < 3; part++) {
                        data[at * 4 + part] = own[part] / count;
                    }

                    data[at * 4 + 3] = Math.round(255 * Math.max(0, share));
                }
            }
        }
    }

    context.putImageData(image, 0, 0);
    return send(await canvas.convertToBlob({ type: 'image/webp', quality: 0.88 }), width, height, 'This picture', maxBytes);
}

/** Scales a picture down, stores it as WebP in the app, and says what it is called there. */
async function keep(file, maxSide, maxBytes) {
    let bitmap;
    try {
        bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' });
    } catch {
        return { message: `“${file.name || 'What was pasted'}” isn’t a picture that the browser can read.` };
    }

    const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
    const width = Math.max(1, Math.round(bitmap.width * scale));
    const height = Math.max(1, Math.round(bitmap.height * scale));
    const canvas = new OffscreenCanvas(width, height);
    const context = canvas.getContext('2d');
    context.imageSmoothingQuality = 'high';
    context.drawImage(bitmap, 0, 0, width, height);
    bitmap.close();
    let blob = await canvas.convertToBlob({ type: 'image/webp', quality: 0.85 });
    if (blob.type !== 'image/webp') {
        // A browser that can't write WebP gives a PNG instead, which is far too large for a photo.
        blob = await canvas.convertToBlob({ type: 'image/jpeg', quality: 0.85 });
    }

    const kept = await send(blob, width, height, `“${file.name}”`, maxBytes);
    return kept.message ? kept : { ...kept, name: (file.name || '').replace(/\.[^.]+$/, '') };
}

async function send(blob, width, height, what, maxBytes) {
    if (blob.size > maxBytes) {
        return { message: `${what} is larger than ${Math.round(maxBytes / 1048576)} MB even after it was scaled down, so it isn’t kept.` };
    }

    try {
        const reply = await fetch('pictures', { method: 'POST', headers: headers(), body: blob });
        const answer = await reply.json();
        if (!reply.ok) {
            return { message: answer.message };
        }

        urls.set(answer.file, Promise.resolve(URL.createObjectURL(blob)));
        return { file: answer.file, width, height };
    } catch {
        return { message: 'The picture could not be sent to SharpSticks.' };
    }
}

/**
 * Takes the pictures that are dropped on the page, pasted, or chosen with the file field, and tells the pane
 * about each one, and how much room there is for pictures. Returns what ends that.
 */
export function watch(pane, field, dotnet, maxSide, maxBytes) {
    const isPictures = (data) => !!data && [...data.items].some((item) => item.kind === 'file')
        && [...data.items].every((item) => item.kind !== 'file' || item.type.startsWith('image/'));
    const take = async (files, chosen = false) => {
        for (const file of files) {
            const kept = await keep(file, maxSide, maxBytes);
            if (stopped) {
                // The pane is gone, and its reference with it.
                return;
            }

            await dotnet.invokeMethodAsync('OnPicture', { ...kept, chosen });
        }
    };
    let allowed = false;
    let stopped = false;
    const over = (event) => {
        if (allowed && isPictures(event.dataTransfer)) {
            // Without this the browser would show the file in place of the editor.
            event.preventDefault();
            event.dataTransfer.dropEffect = 'copy';
            pane.classList.add('drop');
        }
    };
    const leave = (event) => {
        if (!event.relatedTarget) {
            pane.classList.remove('drop');
        }
    };
    const drop = (event) => {
        pane.classList.remove('drop');
        if (allowed && isPictures(event.dataTransfer)) {
            event.preventDefault();
            take([...event.dataTransfer.files]);
        }
    };
    const paste = (event) => {
        const files = [...(event.clipboardData?.files ?? [])].filter((file) => file.type.startsWith('image/'));
        if (allowed && files.length > 0 && !document.querySelector('[role=dialog]')) {
            event.preventDefault();
            take(files);
        }
    };
    const chosen = () => {
        const files = [...field.files];
        field.value = '';
        take(files, true);
    };
    const sizes = new ResizeObserver((entries) => {
        const { width, height } = entries[entries.length - 1].contentRect;
        if (!stopped && width > 0 && height > 0) {
            dotnet.invokeMethodAsync('OnSize', width, height);
        }
    });
    document.addEventListener('dragover', over);
    document.addEventListener('dragleave', leave);
    document.addEventListener('drop', drop);
    document.addEventListener('paste', paste);
    field.addEventListener('change', chosen);
    return {
        // Whether a device is shown that can have pictures. Without one, a dropped file is not for this pane.
        allow(value) {
            allowed = value;
        },
        // The part with the pictures is a new element each time the pane is unfolded.
        measure(id) {
            sizes.disconnect();
            const part = document.getElementById(id);
            if (part) {
                sizes.observe(part);
            }
        },
        stop() {
            stopped = true;
            allowed = false;
            sizes.disconnect();
            document.removeEventListener('dragover', over);
            document.removeEventListener('dragleave', leave);
            document.removeEventListener('drop', drop);
            document.removeEventListener('paste', paste);
            field.removeEventListener('change', chosen);
        },
    };
}
