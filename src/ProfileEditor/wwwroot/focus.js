/** Tells the page each time its window comes to the front or goes to the back. Returns whether it is in front now. */
export function watch(page) {
	window.addEventListener('focus', () => page.invokeMethod('OnFocus', true));
	window.addEventListener('blur', () => page.invokeMethod('OnFocus', false));
	return document.hasFocus();
}
