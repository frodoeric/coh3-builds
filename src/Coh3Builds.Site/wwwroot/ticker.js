// Ticks for the alarm (alarm.js) four times a second. A worker's timers keep running when the
// tab is in the background (the game in full screen), where the page's own timers get slowed down.
let timer = null;
onmessage = event => {
  clearInterval(timer);
  timer = event.data === 'start' ? setInterval(() => postMessage(0), 250) : null;
};
