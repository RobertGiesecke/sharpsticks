// Tells a pointer that somebody moves from one that rests while the page moves under it: the list is scrolled with the
// keys or the wheel, or a dialog closes. The browser sends the same events for both, but the place on the screen stays.
let last = null;
let isResting = false;
let next = null;

const options = { capture: true, passive: true };
const isWhereItWas = args => last !== null && args.screenX === last.x && args.screenY === last.y;

// Comes before the mouseenter of the element, and that before the mousemove.
window.addEventListener('mouseover', args => { isResting = isWhereItWas(args); }, options);
window.addEventListener('mousemove', args => {
	if (isWhereItWas(args)) {
		return;
	}

	last = { x: args.screenX, y: args.screenY };
	next?.resolve();
	next = null;
}, options);

/** Whether the pointer came to what it is on without being moved. */
export const rests = () => isResting;

/** Done when the pointer is moved again. */
export function moved() {
	next ??= Promise.withResolvers();
	return next.promise;
}
