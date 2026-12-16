// Browser WebRTC transport for MTile's rollback netcode.
//
// Mirrors MTile.Rtc/RtcConnection.cs on the desktop side and is wire-compatible with it:
//   • one RTCPeerConnection + one data channel named "mtile", {ordered:false, maxRetransmits:0};
//   • non-trickle signaling — ICE gathering completes BEFORE the blob is produced, so every
//     candidate is embedded in the SDP and the blob is the whole handshake;
//   • blob format = base64(UTF8(JSON {"type":"offer"|"answer","sdp":"..."})), single line.
//     The browser host's offer also carries "mtile":{"stage":..,"build":..} (the lobby's
//     stage choice + build id) so the joiner knows the level before building Game1; it
//     rides inside the blob, so the Firestore room doc schema is unchanged. Decoders
//     ignore unknown fields.
//
// Deliberately free of DOM coupling: the entry points are plain async functions, so a
// signaling server (signaling.js) or manual copy/paste lobby can drive them identically.
//
// C# callbacks (on the DotNetObjectReference handed to init):
//   OnRtcOpen()                  — data channel open, safe to start the game loop
//   OnRtcMessage(byte[])         — one InputCodec packet (falls back to OnRtcMessageB64)
//   OnRtcMessageB64(string)      — base64 fallback if byte[] interop is unavailable
//   OnRtcState(string)           — RTCPeerConnection / DataChannel state transitions
(function () {
    'use strict';

    var DEFAULT_ICE_SERVERS = [
        { urls: ['stun:stun.l.google.com:19302', 'stun:stun1.l.google.com:19302'] }
    ];
    var ICE_TIMEOUT_MS = 5000;

    var pc = null;
    var channel = null;
    var dotnetRef = null;
    var sawFirstMessage = false;
    var inboundBase64 = false;
    var sessionSeq = 0;        // bumped on every new connection or close() to drop stale events
    var lastReportedState = '';
    var cancelIceWait = null;  // aborts an in-flight waitForIce when close() is called

    // ── ICE config normalization (supports legacy string[] AND credentialed TURN objects) ──
    function normalizeIceServers(input) {
        var src = input;
        if (!src || (Array.isArray(src) && src.length === 0)) {
            src = (window.mtileNetConfig && window.mtileNetConfig.iceServers) || DEFAULT_ICE_SERVERS;
        }
        if (typeof src === 'string') {
            return [{ urls: [src] }];
        }
        if (!Array.isArray(src) || src.length === 0) {
            return DEFAULT_ICE_SERVERS;
        }
        // Legacy shape: ['stun:...', 'stun:...']
        var allStrings = true;
        for (var i = 0; i < src.length; i++) {
            if (typeof src[i] !== 'string') { allStrings = false; break; }
        }
        if (allStrings) {
            return [{ urls: src.slice() }];
        }
        var out = [];
        for (var j = 0; j < src.length; j++) {
            var entry = src[j];
            if (!entry) continue;
            if (typeof entry === 'string') {
                out.push({ urls: [entry] });
                continue;
            }
            if (!entry.urls || (Array.isArray(entry.urls) && entry.urls.length === 0)) continue;
            var clean = { urls: Array.isArray(entry.urls) ? entry.urls.slice() : entry.urls };
            if (typeof entry.username === 'string' && entry.username.length > 0)
                clean.username = entry.username;
            if (typeof entry.credential === 'string' && entry.credential.length > 0)
                clean.credential = entry.credential;
            if (typeof entry.credentialType === 'string' && entry.credentialType.length > 0)
                clean.credentialType = entry.credentialType;
            out.push(clean);
        }
        return out.length > 0 ? out : DEFAULT_ICE_SERVERS;
    }

    // ── blob codec ───────────────────────────────────────────────────────────────
    function bytesToBase64(bytes) {
        var bin = '';
        // Chunked so a large SDP never blows the argument limit of String.fromCharCode.
        for (var i = 0; i < bytes.length; i += 0x8000)
            bin += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
        return btoa(bin);
    }

    function base64ToBytes(b64) {
        var bin = atob(b64);
        var bytes = new Uint8Array(bin.length);
        for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
        return bytes;
    }

    function encodeBlob(desc, meta) {
        if (!desc || !desc.sdp) throw new Error('local description unavailable (connection was closed)');
        var obj = { type: desc.type, sdp: desc.sdp };
        if (meta) obj.mtile = meta;
        var json = JSON.stringify(obj);
        return bytesToBase64(new TextEncoder().encode(json));
    }

    function decodeBlob(blob) {
        // Strip every whitespace char — base64 has none, and copy/paste through a textarea
        // happily introduces newlines.
        var clean = String(blob || '').replace(/\s+/g, '');
        if (clean.length === 0) throw new Error('empty signaling blob');
        var json;
        try {
            json = JSON.parse(new TextDecoder().decode(base64ToBytes(clean)));
        } catch (e) {
            throw new Error('That text is incomplete. Copy all of it.');
        }
        if (!json || typeof json.sdp !== 'string' || json.sdp.length === 0) {
            throw new Error('signaling blob is missing SDP data');
        }
        return { type: String(json.type || '').toLowerCase(), sdp: json.sdp, mtile: json.mtile || null };
    }

    // ── .NET callbacks ───────────────────────────────────────────────────────────
    function invokeAsync(name, arg) {
        if (!dotnetRef) return;
        try {
            var p = (arg === undefined)
                ? dotnetRef.invokeMethodAsync(name)
                : dotnetRef.invokeMethodAsync(name, arg);
            if (p && p.catch) p.catch(function (e) { console.error('mtileRtc: ' + name + ' threw', e); });
        } catch (e) {
            console.error('mtileRtc: ' + name + ' failed', e);
        }
    }

    function reportState(seq, state) {
        if (seq !== sessionSeq || !state) return;
        if (state === lastReportedState) return;
        lastReportedState = state;
        invokeAsync('OnRtcState', state);
    }

    function deliver(seq, data) {
        if (seq !== sessionSeq || !dotnetRef) return;
        var bytes = null;
        if (data instanceof ArrayBuffer) bytes = new Uint8Array(data);
        else if (data instanceof Uint8Array) bytes = data;
        if (bytes === null) { console.warn('mtileRtc: dropped non-binary message'); return; }

        if (!inboundBase64) {
            try {
                dotnetRef.invokeMethod('OnRtcMessage', bytes);
                sawFirstMessage = true;
                return;
            } catch (e) {
                if (sawFirstMessage) { console.error('mtileRtc: OnRtcMessage threw', e); return; }
                // First packet failed — assume byte[] marshaling isn't available under sync
                // interop on this runtime and latch to the base64 path for the whole session.
                console.warn('mtileRtc: byte[] interop failed, falling back to base64', e);
                inboundBase64 = true;
            }
        }
        try {
            dotnetRef.invokeMethod('OnRtcMessageB64', bytesToBase64(bytes));
            sawFirstMessage = true;
        } catch (e) {
            console.error('mtileRtc: OnRtcMessageB64 threw', e);
        }
    }

    // ── connection plumbing ──────────────────────────────────────────────────────
    function tearDown() {
        sessionSeq++;
        lastReportedState = '';
        if (cancelIceWait) {
            var cancel = cancelIceWait;
            cancelIceWait = null;
            cancel();
        }
        var oldCh = channel;
        var oldPc = pc;
        channel = null;
        pc = null;
        if (oldCh) {
            oldCh.onopen = null;
            oldCh.onclose = null;
            oldCh.onerror = null;
            oldCh.onmessage = null;
            try { oldCh.close(); } catch (e) { /* ignore */ }
        }
        if (oldPc) {
            oldPc.onconnectionstatechange = null;
            oldPc.oniceconnectionstatechange = null;
            oldPc.ondatachannel = null;
            try { oldPc.close(); } catch (e) { /* ignore */ }
        }
    }

    function bindChannel(dc, seq) {
        if (seq !== sessionSeq) {
            try { dc.close(); } catch (e) { /* ignore */ }
            return;
        }
        channel = dc;
        dc.binaryType = 'arraybuffer';
        dc.onopen = function () {
            if (seq !== sessionSeq || dc !== channel) return;
            invokeAsync('OnRtcOpen');
        };
        dc.onclose = function () {
            if (seq !== sessionSeq || dc !== channel) return;
            reportState(seq, 'closed');
        };
        dc.onerror = function (e) {
            if (seq !== sessionSeq || dc !== channel) return;
            console.error('mtileRtc: data channel error', e);
            reportState(seq, 'failed');
        };
        dc.onmessage = function (ev) { deliver(seq, ev.data); };
        // The answerer can receive an already-open channel; onopen would never fire.
        if (dc.readyState === 'open') invokeAsync('OnRtcOpen');
    }

    function makePeerConnection(iceServersInput) {
        tearDown();
        var seq = sessionSeq;
        var servers = normalizeIceServers(iceServersInput);
        var p = new RTCPeerConnection({ iceServers: servers });
        pc = p;

        p.onconnectionstatechange = function () {
            if (seq !== sessionSeq || p !== pc) return;
            reportState(seq, p.connectionState);
        };
        // Safari and some Chromium builds report ICE drops via iceConnectionState sooner
        // than connectionState; forward transitions consistently without spamming duplicates.
        p.oniceconnectionstatechange = function () {
            if (seq !== sessionSeq || p !== pc) return;
            var s = p.iceConnectionState;
            if (s === 'failed' || s === 'closed' || s === 'disconnected') {
                reportState(seq, s);
            } else if ((s === 'connected' || s === 'completed')
                       && p.connectionState !== 'failed' && p.connectionState !== 'closed') {
                reportState(seq, 'connected');
            }
        };
        return { p: p, seq: seq };
    }

    // Non-trickle: block until every candidate is in localDescription, or give up after
    // ICE_TIMEOUT_MS and ship whatever gathered (host candidates alone work on a LAN).
    // Rejects immediately with Error('cancelled') if close() runs mid-gather.
    function waitForIce(p, seq, timeoutMs) {
        return new Promise(function (resolve, reject) {
            if (seq !== sessionSeq || p !== pc) { reject(new Error('cancelled')); return; }
            if (p.iceGatheringState === 'complete') { resolve(); return; }

            var done = false;
            var timer = null;
            function cleanup() {
                if (timer !== null) { clearTimeout(timer); timer = null; }
                p.removeEventListener('icegatheringstatechange', onChange);
                p.removeEventListener('icecandidate', onCandidate);
                if (cancelIceWait === cancelFn) cancelIceWait = null;
            }
            function finish() {
                if (done) return;
                done = true;
                cleanup();
                if (seq !== sessionSeq || p !== pc) reject(new Error('cancelled'));
                else resolve();
            }
            function cancelFn() {
                if (done) return;
                done = true;
                cleanup();
                reject(new Error('cancelled'));
            }
            function onChange() { if (p.iceGatheringState === 'complete') finish(); }
            // Some browsers signal the end of gathering only via the null candidate.
            function onCandidate(ev) { if (!ev.candidate) finish(); }

            cancelIceWait = cancelFn;
            p.addEventListener('icegatheringstatechange', onChange);
            p.addEventListener('icecandidate', onCandidate);
            timer = setTimeout(finish, timeoutMs);
        });
    }

    // ── public surface ───────────────────────────────────────────────────────────
    window.mtileRtc = {
        init: function (ref) {
            dotnetRef = ref;
        },

        // Host: build the channel first (it must exist before createOffer so the SDP
        // carries the SCTP m-line), then gather and return the offer blob.
        // iceServers may be null (uses window.mtileNetConfig / default STUN), string[],
        // or RTCIceServer[] with optional TURN username/credential.
        // stage / build (optional) ride the blob as "mtile" metadata — see readOfferMeta.
        createOffer: async function (iceServers, stage, build) {
            var created = makePeerConnection(iceServers);
            var p = created.p, seq = created.seq;
            bindChannel(p.createDataChannel('mtile', { ordered: false, maxRetransmits: 0 }), seq);

            var offer = await p.createOffer();
            if (seq !== sessionSeq || p !== pc) throw new Error('cancelled');
            await p.setLocalDescription(offer);
            await waitForIce(p, seq, ICE_TIMEOUT_MS);
            if (seq !== sessionSeq || p !== pc) throw new Error('cancelled');
            var meta = (stage || build) ? { stage: String(stage || ''), build: String(build || '') } : null;
            return encodeBlob(p.localDescription, meta);
        },

        // Joiner: peek the host's lobby settings without touching any connection state.
        // Returns "stage\nbuild", or "" for a blob that carries none (an older build,
        // which by definition is a different version). Throws on an undecodable blob.
        readOfferMeta: function (offerBlob) {
            var d = decodeBlob(offerBlob);
            if (d.type !== 'offer') throw new Error('that blob is an ' + (d.type || 'unknown') + ', not an offer');
            if (!d.mtile) return '';
            return String(d.mtile.stage || '') + '\n' + String(d.mtile.build || '');
        },

        // Joiner: apply the host's offer and return the answer blob to paste back.
        acceptOfferCreateAnswer: async function (offerBlob, iceServers) {
            var d = decodeBlob(offerBlob);
            if (d.type !== 'offer') throw new Error('that blob is an ' + (d.type || 'unknown') + ', not an offer');
            var offer = { type: d.type, sdp: d.sdp };
            var created = makePeerConnection(iceServers);
            var p = created.p, seq = created.seq;
            p.ondatachannel = function (ev) { bindChannel(ev.channel, seq); };

            await p.setRemoteDescription(offer);
            if (seq !== sessionSeq || p !== pc) throw new Error('cancelled');
            var answer = await p.createAnswer();
            if (seq !== sessionSeq || p !== pc) throw new Error('cancelled');
            await p.setLocalDescription(answer);
            await waitForIce(p, seq, ICE_TIMEOUT_MS);
            if (seq !== sessionSeq || p !== pc) throw new Error('cancelled');
            return encodeBlob(p.localDescription);
        },

        // Host: finalize with the joiner's answer.
        acceptAnswer: async function (answerBlob) {
            var p = pc, seq = sessionSeq;
            if (!p) throw new Error('no peer connection — create an offer first');
            var d = decodeBlob(answerBlob);
            if (d.type !== 'answer') {
                throw new Error('that text isn\'t the reply. Paste the one from the other player');
            }
            if (seq !== sessionSeq || p !== pc) throw new Error('cancelled');
            await p.setRemoteDescription({ type: d.type, sdp: d.sdp });
        },

        // Accepts a Uint8Array (the normal .NET byte[] marshaling), a plain number array,
        // an ArrayBuffer, or a base64 string — whichever the interop layer hands us.
        send: function (data) {
            if (!channel || channel.readyState !== 'open') return;
            var bytes = null;
            if (data instanceof Uint8Array) bytes = data;
            else if (data instanceof ArrayBuffer) bytes = new Uint8Array(data);
            else if (Array.isArray(data)) bytes = new Uint8Array(data);
            else if (typeof data === 'string') bytes = base64ToBytes(data);
            if (bytes === null) throw new Error('mtileRtc.send: unsupported payload type');

            try { channel.send(bytes); }
            catch (e) { console.warn('mtileRtc: send failed', e); }
        },

        // Live connection diagnostics for the in-game PvP HUD (ping + candidate type).
        getStats: async function () {
            if (!pc) return null;
            var out = {
                rttMs: -1,
                candidateType: '',
                state: pc.connectionState || '',
                iceState: pc.iceConnectionState || '',
                channelState: channel ? channel.readyState : 'none',
                bytesSent: 0,
                bytesReceived: 0,
            };
            try {
                var report = await pc.getStats();
                var activePair = null;
                var remotes = {};
                report.forEach(function (stat) {
                    if (stat.type === 'remote-candidate') remotes[stat.id] = stat;
                    if (stat.type === 'candidate-pair' && (stat.nominated || stat.state === 'succeeded')) {
                        if (!activePair || stat.nominated) activePair = stat;
                    }
                    if (stat.type === 'data-channel' && stat.label === 'mtile') {
                        out.bytesSent = stat.bytesSent || 0;
                        out.bytesReceived = stat.bytesReceived || 0;
                    }
                });
                if (activePair) {
                    if (typeof activePair.currentRoundTripTime === 'number' && isFinite(activePair.currentRoundTripTime)) {
                        out.rttMs = Math.round(activePair.currentRoundTripTime * 1000);
                    }
                    var rem = remotes[activePair.remoteCandidateId];
                    if (rem && rem.candidateType) out.candidateType = rem.candidateType;
                }
            } catch (e) { /* best-effort telemetry */ }
            return out;
        },

        isOpen: function () { return !!channel && channel.readyState === 'open'; },

        close: function () {
            tearDown();
        }
    };
})();
