// Messages wait here until the game's next frame. Pings are answered at once: in a hidden tab, the next frame can be a
// minute away.
mergeInto(LibraryManager.library, {
  $toabaLive: { sockets: {}, last: 0 },

  ToabaLiveOpen__deps: ['$toabaLive'],
  ToabaLiveOpen: function (url, greeting, pong) {
    var live = { received: [], socket: null };
    var hello = UTF8ToString(greeting);
    var answer = UTF8ToString(pong);
    var id = ++toabaLive.last;
    toabaLive.sockets[id] = live;
    try {
      live.socket = new WebSocket(UTF8ToString(url));
    } catch (e) {
      return id;
    }
    live.socket.onopen = function () { live.socket.send(hello); };
    live.socket.onmessage = function (event) {
      if (typeof event.data !== 'string') return;
      var message = null;
      try {
        message = JSON.parse(event.data);
      } catch (e) {}
      if (message && message.type === 'ping' && live.socket.readyState === 1) live.socket.send(answer);
      live.received.push(event.data);
    };
    return id;
  },

  ToabaLiveReceive__deps: ['$toabaLive'],
  ToabaLiveReceive: function (id) {
    var live = toabaLive.sockets[id];
    if (!live || !live.received.length) return 0;
    var text = live.received.shift();
    var size = lengthBytesUTF8(text) + 1;
    var buffer = _malloc(size);
    stringToUTF8(text, buffer, size);
    return buffer;
  },

  ToabaLiveEnded__deps: ['$toabaLive'],
  ToabaLiveEnded: function (id) {
    var live = toabaLive.sockets[id];
    return !live || !live.socket || live.socket.readyState === 3 ? 1 : 0;
  },

  ToabaLiveSend__deps: ['$toabaLive'],
  ToabaLiveSend: function (id, text) {
    var live = toabaLive.sockets[id];
    if (live && live.socket && live.socket.readyState === 1) live.socket.send(UTF8ToString(text));
  },

  ToabaLiveClose__deps: ['$toabaLive'],
  ToabaLiveClose: function (id) {
    var live = toabaLive.sockets[id];
    delete toabaLive.sockets[id];
    if (live && live.socket) live.socket.close(1000);
  },
});
