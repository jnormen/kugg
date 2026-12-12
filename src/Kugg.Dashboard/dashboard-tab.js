// Keep a background server alive while this tab is open, even if the browser suspends polling.
(() => {
  let socket;
  let reconnect;
  function connect() {
    socket = new WebSocket(new URL('/api/tab', location.href).href.replace(/^http/, 'ws'));
    socket.onclose = () => { reconnect = setTimeout(connect, 1000); };
  }
  window.addEventListener('pageshow', connect);
  window.addEventListener('pagehide', () => {
    clearTimeout(reconnect);
    if (socket) {
      socket.onclose = null;
      socket.close();
    }
  });
})();
