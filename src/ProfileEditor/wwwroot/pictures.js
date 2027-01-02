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

/** The color that most of the edge of a picture has, or null if there is no such color, and the mean of all that is there. */
function edgeOf({ width, height, data }) {
    const edge = [];
    for (let x = 0; x < width; x++) {
        edge.push(x, (height - 1) * width + x);
    }

    for (let y = 0; y < height; y++) {
        edge.push(y * width, y * width + width - 1);
    }

    const parts = [0, 1, 2].map((part) => edge.map((at) => data[at * 4 + part]));
    const middle = parts.map((values) => [...values].sort((a, b) => a - b)[edge.length >> 1]);
    const mean = parts.map((values) => Math.round(values.reduce((sum, value) => sum + value, 0) / edge.length));
    const alike = edge.filter((at) => middle.every((value, part) => Math.abs(data[at * 4 + part] - value) <= 14)).length;
    return { color: alike >= edge.length * 0.5 ? middle : null, mean };
}

/**
 * Says of each pixel whether it is of the device: null for a photo in which nobody can tell. And what is to be where
 * nothing is left of the picture: null for nothing at all.
 */
function deviceIn(image) {
    const { data } = image;
    let clear = 0;
    for (let at = 3; at < data.length; at += 4) {
        clear += data[at] < 16 ? 1 : 0;
    }

    if (clear > data.length / 4 * 0.03) {
        return { isDevice: (at) => data[at * 4 + 3] >= 16, fill: null };
    }

    const { color, mean } = edgeOf(image);
    return {
        isDevice: color && ((at) => Math.abs(data[at * 4] - color[0]) > 14 || Math.abs(data[at * 4 + 1] - color[1]) > 14 || Math.abs(data[at * 4 + 2] - color[2]) > 14),
        fill: `rgb(${(color ?? mean).join(' ')})`,
    };
}

/**
 * Where a picture is probably to be cut in two: in the middle of the widest gap between two parts of the device. As a share
 * of its width, or of its height for a line from side to side.
 */
export async function cutAt(name) {
    const { image } = await pixels(name, 300) ?? {};
    const { isDevice } = image ? deviceIn(image) : {};
    if (isDevice) {
        const { width, height } = image;
        for (const isAcross of [false, true]) {
            const [length, other] = isAcross ? [height, width] : [width, height];
            let [last, gap, middle] = [-1, 0, 0];
            for (let line = 0; line < length; line++) {
                let count = 0;
                for (let on = 0; on < other; on++) {
                    count += isDevice(isAcross ? line * width + on : on * width + line) ? 1 : 0;
                }

                if (count > other * 0.01) {
                    if (last >= 0 && line - last - 1 > gap) {
                        [gap, middle] = [line - last - 1, (line + last) / 2];
                    }

                    last = line;
                }
            }

            if (gap > 0) {
                return { at: (middle + 0.5) / length, isAcross };
            }
        }
    }

    return { at: 0.5, isAcross: false };
}

/**
 * Where the device is in a picture, in shares of its width.
 * tops: where it begins in each of 100 columns, from the top. -1 for a column without any of it.
 * base: the middle of its lowest part, how far down that goes, and half its width.
 * rows: from where to where it is in each of the rows from the top, one after the other. Each is as high as a 40th of the width.
 * All are empty for a photo in which nobody can tell.
 * light: how bright it is, see lightOf.
 */
export async function placesOf(name) {
    const { image } = await pixels(name, 300) ?? {};
    const { isDevice } = image ? deviceIn(image) : {};
    const light = image ? lightOf(image) : [];
    if (!isDevice) {
        return { tops: [], base: null, rows: [], light };
    }

    const { width, height } = image;
    const tops = new Array(100).fill(-1);
    for (let x = 0; x < width; x++) {
        const column = Math.floor(x / width * tops.length);
        for (let y = 0; y < height - 1; y++) {
            // A single pixel is only a speck.
            if (isDevice(y * width + x) && isDevice((y + 1) * width + x)) {
                tops[column] = tops[column] < 0 ? y / width : Math.min(tops[column], y / width);
                break;
            }
        }
    }

    return { tops, base: baseOf(isDevice, width, height), rows: rowsOf(isDevice, width, height), light };
}

/** How bright a picture is in squares of a 40th of its width, 0 to 1, row by row from the top. -1 for one that is mostly transparent. */
function lightOf({ width, height, data }) {
    const rows = [];
    const side = width / 40;
    for (let top = 0; top < height; top += side) {
        const row = [];
        for (let left = 0; left < 40; left++) {
            let [count, seen, sum] = [0, 0, 0];
            for (let y = Math.floor(top); y < Math.min(top + side, height); y++) {
                for (let x = Math.floor(left * side); x < Math.min((left + 1) * side, width); x++) {
                    const at = (y * width + x) * 4;
                    const alpha = data[at + 3] / 255;
                    count++;
                    seen += alpha;
                    sum += alpha * (data[at] * 0.2126 + data[at + 1] * 0.7152 + data[at + 2] * 0.0722) / 255;
                }
            }

            row.push(seen > count / 2 ? Math.round(sum / seen * 100) / 100 : -1);
        }

        rows.push(row);
    }

    return rows;
}

function rowsOf(isDevice, width, height) {
    const rows = [];
    const high = width / 40;
    for (let top = 0; top < height; top += high) {
        const [first, last] = [Math.floor(top), Math.min(Math.floor(top + high), height)];
        const row = [];
        let from = -1;
        for (let x = 0; x <= width; x++) {
            let count = 0;
            for (let y = first; x < width && y < last; y++) {
                count += isDevice(y * width + x) ? 1 : 0;
            }

            // A thin line, as that of a cable or of what was drawn around it, hides nothing.
            const isThere = count > (last - first) * 0.4;
            if (isThere && from < 0) {
                from = x;
            } else if (!isThere && from >= 0) {
                if (x - from > width * 0.01) {
                    row.push(from / width, x / width);
                }

                from = -1;
            }
        }

        rows.push(row);
    }

    return rows;
}

function baseOf(isDevice, width, height) {
    // A few pixels in a row are only a speck.
    const isRow = (y) => {
        let count = 0;
        for (let x = 0; x < width; x++) {
            count += isDevice(y * width + x) ? 1 : 0;
        }

        return count >= width * 0.02;
    };
    let [top, bottom] = [0, height - 1];
    while (bottom >= 0 && !isRow(bottom)) {
        bottom--;
    }

    while (top < bottom && !isRow(top)) {
        top++;
    }

    if (bottom < 0) {
        return null;
    }

    // The picture can show the device twice, so it is the widest piece, and not all of them.
    const rows = Math.max(1, Math.round((bottom - top + 1) * 0.03));
    let [from, widest] = [-1, [0, 0]];
    for (let x = 0; x <= width; x++) {
        let isThere = false;
        for (let y = bottom - rows + 1; x < width && y <= bottom; y++) {
            isThere ||= isDevice(y * width + x);
        }

        if (isThere && from < 0) {
            from = x;
        } else if (!isThere && from >= 0) {
            widest = x - from > widest[1] - widest[0] ? [from, x] : widest;
            from = -1;
        }
    }

    return { x: (widest[0] + widest[1]) / 2 / width, y: (bottom + 1) / width, radius: (widest[1] - widest[0]) / 2 / width };
}

/**
 * Takes the chips out of a side of a cut: what hangs on the line and is tiny beside the largest thing there, as the tip of a
 * base that the line went through. The picture isn't changed by that, only what it is trimmed to.
 * @param mask 1 for each pixel of the device on this side. 0 for a chip afterwards.
 * @param isAtLine Whether a pixel is beside the line.
 */
function dropChips(mask, width, isAtLine) {
    const things = [];
    const next = [];
    for (let start = 0; start < mask.length; start++) {
        if (mask[start] !== 1) {
            continue;
        }

        // 2 for a pixel that belongs to a thing already.
        const thing = { pixels: [], hangs: false };
        mask[start] = 2;
        next.push(start);
        while (next.length > 0) {
            const at = next.pop();
            const x = at % width;
            thing.pixels.push(at);
            thing.hangs ||= isAtLine(x, (at - x) / width);
            for (const beside of [x > 0 ? at - 1 : -1, x < width - 1 ? at + 1 : -1, at - width, at + width]) {
                if (beside >= 0 && mask[beside] === 1) {
                    mask[beside] = 2;
                    next.push(beside);
                }
            }
        }

        things.push(thing);
    }

    const largest = things.reduce((most, thing) => Math.max(most, thing.pixels.length), 0);
    for (const thing of things) {
        if (thing.hangs && thing.pixels.length < largest * 0.01) {
            for (const at of thing.pixels) {
                mask[at] = 0;
            }
        }
    }
}

/**
 * Stores both sides of a line through a picture as pictures of their own, without the empty space around what is on them.
 * @param line From where to where, as shares of the width and the height: x, y, x, y. PictureCuts.IsFirst says which side is the first.
 * @param boxes For each side what has to stay, as left, top, right and bottom. Empty for nothing.
 */
export async function cut(name, line, boxes, maxBytes) {
    const { canvas, image } = await pixels(name, Infinity) ?? {};
    if (!canvas) {
        return { message: 'The picture isn’t here, so it can’t be cut.' };
    }

    const { width, height } = image;
    const { isDevice, fill } = deviceIn(image);
    const [x1, y1, x2, y2] = [line[0] * width, line[1] * height, line[2] * width, line[3] * height];
    const length = Math.hypot(x2 - x1, y2 - y1);
    const [alongX, alongY] = [(x2 - x1) / length, (y2 - y1) / length];
    const far = 2 * (width + height);
    const parts = [];
    for (const side of [1, -1]) {
        // All of this side, and in it the rows and columns with something of the device.
        const own = { left: width, top: height, right: 0, bottom: 0 };
        const depth = (x, y) => side * (alongX * (y + 0.5 - y1) - alongY * (x + 0.5 - x1));
        const mask = new Uint8Array(width * height);
        const rows = new Uint32Array(height);
        const columns = new Uint32Array(width);
        for (let y = 0; y < height; y++) {
            for (let x = 0; x < width; x++) {
                if (depth(x, y) > 0) {
                    if (x < own.left) own.left = x;
                    if (x >= own.right) own.right = x + 1;
                    if (y < own.top) own.top = y;
                    if (y >= own.bottom) own.bottom = y + 1;
                    mask[y * width + x] = isDevice?.(y * width + x) ? 1 : 0;
                }
            }
        }

        dropChips(mask, width, (x, y) => depth(x, y) < 2);
        for (let at = 0; at < mask.length; at++) {
            if (mask[at]) {
                rows[Math.floor(at / width)]++;
                columns[at % width]++;
            }
        }

        // One pixel alone in a row is only noise.
        const isUsed = (count) => count > 1;
        let { left, top, right, bottom } = own;
        if (columns.some(isUsed) && rows.some(isUsed)) {
            const found = [columns.findIndex(isUsed), rows.findIndex(isUsed), columns.findLastIndex(isUsed) + 1, rows.findLastIndex(isUsed) + 1];
            const margin = Math.round(Math.max(found[2] - found[0], found[3] - found[1]) * 0.03);
            left = Math.max(left, found[0] - margin);
            top = Math.max(top, found[1] - margin);
            right = Math.min(right, found[2] + margin);
            bottom = Math.min(bottom, found[3] + margin);
        }

        const box = boxes[parts.length];
        if (box.length > 0) {
            left = Math.max(0, Math.min(left, Math.floor(box[0] * width)));
            top = Math.max(0, Math.min(top, Math.floor(box[1] * height)));
            right = Math.min(width, Math.max(right, Math.ceil(box[2] * width)));
            bottom = Math.min(height, Math.max(bottom, Math.ceil(box[3] * height)));
        }

        const part = new OffscreenCanvas(right - left, bottom - top);
        const context = part.getContext('2d');
        if (fill) {
            context.fillStyle = fill;
            context.fillRect(0, 0, part.width, part.height);
        }

        context.translate(-left, -top);
        context.beginPath();
        context.moveTo(x1 - alongX * far, y1 - alongY * far);
        context.lineTo(x2 + alongX * far, y2 + alongY * far);
        context.lineTo(x2 + (alongX - side * alongY) * far, y2 + (alongY + side * alongX) * far);
        context.lineTo(x1 - (alongX + side * alongY) * far, y1 - (alongY - side * alongX) * far);
        context.clip();
        context.drawImage(canvas, 0, 0);
        const kept = await send(await part.convertToBlob({ type: 'image/webp', quality: 0.9 }), part.width, part.height, 'A part of this picture', maxBytes);
        if (kept.message) {
            return kept;
        }

        parts.push({ ...kept, left: left / width, top: top / height, across: part.width / width, down: part.height / height });
    }

    return { parts };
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
