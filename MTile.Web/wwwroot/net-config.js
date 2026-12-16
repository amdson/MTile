// Network / ICE configuration for MTile browser PvP (consumed by mtileRtc.js).
//
// Centralizes STUN and optional credentialed TURN servers in one place so NAT
// traversal can be upgraded without touching transport or C# lobby code
// (see Plans/INTERNET_READY_PLAN.md Phase 2).
//
// Browser RTCPeerConnection accepts both bare STUN entries and credentialed TURN
// entries:
//   { urls: ['stun:stun.l.google.com:19302', 'stun:stun1.l.google.com:19302'] }
//   {
//     urls: ['turn:turn.example.com:3478?transport=udp', 'turns:turn.example.com:5349?transport=tcp'],
//     username: 'YOUR_TURN_USERNAME',
//     credential: 'YOUR_TURN_CREDENTIAL',
//   }
//
// STUN handles most home/office NATs; add a managed TURN service (e.g. Cloudflare
// TURN, Metered Open Relay, or self-hosted coturn) to support symmetric NAT / CGNAT
// (mobile hotspots, restrictive corporate networks).
window.mtileNetConfig = {
    iceServers: [
        {
            urls: [
                'stun:stun.l.google.com:19302',
                'stun:stun1.l.google.com:19302',
            ],
        },
        // Optional TURN server (uncomment and fill credentials to relay symmetric NATs):
        // {
        //     urls: [
        //         'turn:your-turn-host.example:3478?transport=udp',
        //         'turns:your-turn-host.example:5349?transport=tcp',
        //     ],
        //     username: '',
        //     credential: '',
        // },
    ],
};
