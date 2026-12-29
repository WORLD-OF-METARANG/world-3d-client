mergeInto(LibraryManager.library, {
    RealtimeWebGLWebSocketIsBrowserOnline: function () {
        return navigator.onLine ? 1 : 0;
    },

    RealtimeWebGLWebSocketConfigureVisibilityMessages: function (urlPtr, hiddenMessagePtr, visibleMessagePtr) {
        Module.RealtimeWebGLVisibilityMessages = Module.RealtimeWebGLVisibilityMessages || {};
        try {
            var url = UTF8ToString(urlPtr);
            var hiddenMessage = UTF8ToString(hiddenMessagePtr);
            var visibleMessage = UTF8ToString(visibleMessagePtr);

            var wsData = Module.RealtimeWebGLVisibilityMessages[url] = Module.RealtimeWebGLVisibilityMessages[url] || {};
            wsData.hiddenMessage = hiddenMessage;
            wsData.visibleMessage = visibleMessage;
            wsData.revision = (wsData.revision || 0) + 1;

            if (!wsData.listenerAttached) {
                wsData.listenerAttached = true;
                var handleVisibilityChange = function () {
                    var currentData = Module.RealtimeWebGLVisibilityMessages[url];
                    if (!currentData) return;
                    var socket = Module.RealtimeWebGLSocketByUrl && Module.RealtimeWebGLSocketByUrl[url];
                    if (socket && socket.readyState === 1) {
                        var message = document.hidden ? currentData.hiddenMessage : currentData.visibleMessage;
                        if (message) {
                            try { socket.send(message); } catch (e) {}
                        }
                    }
                    currentData.revision = (currentData.revision || 0) + 1;
                };
                document.addEventListener("visibilitychange", handleVisibilityChange);
                wsData.handleVisibilityChange = handleVisibilityChange;
            }
        } catch (e) {}
    },

    RealtimeWebGLWebSocketClearVisibilityMessages: function (urlPtr) {
        Module.RealtimeWebGLVisibilityMessages = Module.RealtimeWebGLVisibilityMessages || {};
        Module.RealtimeWebGLSocketByUrl = Module.RealtimeWebGLSocketByUrl || {};
        try {
            var url = UTF8ToString(urlPtr);
            var wsData = Module.RealtimeWebGLVisibilityMessages[url];
            if (wsData && wsData.listenerAttached) {
                document.removeEventListener("visibilitychange", wsData.handleVisibilityChange);
            }
            delete Module.RealtimeWebGLVisibilityMessages[url];
        } catch (e) {}
    },

    RealtimeWebGLWebSocketGetDocumentHiddenState: function () {
        return document.hidden ? 1 : 0;
    },

    RealtimeWebGLWebSocketGetVisibilityRevision: function () {
        Module.RealtimeWebGLVisibilityMessages = Module.RealtimeWebGLVisibilityMessages || {};
        try {
            var latestRevision = 0;
            for (var url in Module.RealtimeWebGLVisibilityMessages) {
                var wsData = Module.RealtimeWebGLVisibilityMessages[url];
                if (wsData && (wsData.revision || 0) > latestRevision) {
                    latestRevision = wsData.revision;
                }
            }
            return latestRevision;
        } catch (e) {
            return 0;
        }
    },

    RealtimeWebGLWebSocketConnect: function (handle, urlPtr) {
        Module.RealtimeWebGLSockets = Module.RealtimeWebGLSockets || {};
        Module.RealtimeWebGLSocketByUrl = Module.RealtimeWebGLSocketByUrl || {};
        Module.RealtimeWebGLWebSocketEncode = Module.RealtimeWebGLWebSocketEncode || function (value) {
            try { return btoa(unescape(encodeURIComponent(value || ""))); }
            catch (e) { return btoa(value || ""); }
        };

        try {
            var url = UTF8ToString(urlPtr);
            var oldSocket = Module.RealtimeWebGLSockets[handle];

            if (oldSocket) {
                try { oldSocket.close(1000, "Reconnect cleanup"); } catch (e) {}
                delete Module.RealtimeWebGLSockets[handle];
                if (Module.RealtimeWebGLSocketByUrl[url] === oldSocket) {
                    delete Module.RealtimeWebGLSocketByUrl[url];
                }
            }

            var socket = new WebSocket(url);
            Module.RealtimeWebGLSockets[handle] = socket;
            Module.RealtimeWebGLSocketByUrl[url] = socket;

            socket.onopen = function () {
                SendMessage("RealtimeWebGLWebSocketBridge", "HandleWebSocketOpen", String(handle));
            };

            socket.onmessage = function (event) {
                var message = event && event.data ? String(event.data) : "";
                SendMessage("RealtimeWebGLWebSocketBridge", "HandleWebSocketMessage", String(handle) + "|" + Module.RealtimeWebGLWebSocketEncode(message));
            };

            socket.onerror = function () {
                SendMessage("RealtimeWebGLWebSocketBridge", "HandleWebSocketError", String(handle) + "|" + Module.RealtimeWebGLWebSocketEncode("Browser WebSocket error"));
            };

            socket.onclose = function (event) {
                var reason = event && event.reason ? event.reason : "Browser WebSocket closed";
                var code = event && event.code ? event.code : 0;
                SendMessage("RealtimeWebGLWebSocketBridge", "HandleWebSocketClose", String(handle) + "|" + String(code) + "|" + Module.RealtimeWebGLWebSocketEncode(reason));
                delete Module.RealtimeWebGLSockets[handle];
            };

            return 1;
        } catch (e) {
            var message = e && e.message ? e.message : "WebSocket connect exception";
            SendMessage("RealtimeWebGLWebSocketBridge", "HandleWebSocketError", String(handle) + "|" + Module.RealtimeWebGLWebSocketEncode(message));
            return 0;
        }
    },

    RealtimeWebGLWebSocketSend: function (handle, messagePtr) {
        Module.RealtimeWebGLWebSocketEncode = Module.RealtimeWebGLWebSocketEncode || function (value) {
            try { return btoa(unescape(encodeURIComponent(value || ""))); }
            catch (e) { return btoa(value || ""); }
        };

        try {
            var socket = Module.RealtimeWebGLSockets && Module.RealtimeWebGLSockets[handle];
            if (!socket || socket.readyState !== 1) return 0;
            socket.send(UTF8ToString(messagePtr));
            return 1;
        } catch (e) {
            var message = e && e.message ? e.message : "WebSocket send exception";
            SendMessage("RealtimeWebGLWebSocketBridge", "HandleWebSocketError", String(handle) + "|" + Module.RealtimeWebGLWebSocketEncode(message));
            return 0;
        }
    },

    RealtimeWebGLWebSocketClose: function (handle, code, reasonPtr) {
        Module.RealtimeWebGLSocketByUrl = Module.RealtimeWebGLSocketByUrl || {};
        try {
            var socket = Module.RealtimeWebGLSockets && Module.RealtimeWebGLSockets[handle];
            if (!socket) return;
            var reason = UTF8ToString(reasonPtr);
            socket.close(code || 1000, reason || "Client disconnect");
            for (var url in Module.RealtimeWebGLSocketByUrl) {
                if (Module.RealtimeWebGLSocketByUrl[url] === socket) {
                    delete Module.RealtimeWebGLSocketByUrl[url];
                    break;
                }
            }
        } catch (e) {}
    },

    RealtimeWebGLWebSocketGetReadyState: function (handle) {
        var socket = Module.RealtimeWebGLSockets && Module.RealtimeWebGLSockets[handle];
        return socket ? socket.readyState : 3;
    },

    RealtimeWebGLWebSocketDispose: function (handle) {
        Module.RealtimeWebGLSocketByUrl = Module.RealtimeWebGLSocketByUrl || {};
        try {
            var socket = Module.RealtimeWebGLSockets && Module.RealtimeWebGLSockets[handle];
            if (socket) {
                socket.onopen = null;
                socket.onmessage = null;
                socket.onerror = null;
                socket.onclose = null;
                if (socket.readyState === 0 || socket.readyState === 1) socket.close(1000, "Disposed");
                for (var url in Module.RealtimeWebGLSocketByUrl) {
                    if (Module.RealtimeWebGLSocketByUrl[url] === socket) {
                        delete Module.RealtimeWebGLSocketByUrl[url];
                        break;
                    }
                }
            }
            if (Module.RealtimeWebGLSockets) delete Module.RealtimeWebGLSockets[handle];
        } catch (e) {}
    }
});
