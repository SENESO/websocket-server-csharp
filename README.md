# websocket-server-csharp

A WebSocket server that implements the protocol itself, in C#, with no WebSocket library. It does the HTTP upgrade handshake, reads and writes the frames, reassembles fragmented messages, answers pings, validates UTF-8, runs the closing handshake and closes the connection with the right status code when a client breaks the rules.

Built for [Coding Challenge #150](https://codingchallenges.fyi) by John Crickett.

[![ci](https://github.com/SENESO/websocket-server-csharp/actions/workflows/ci.yml/badge.svg)](https://github.com/SENESO/websocket-server-csharp/actions/workflows/ci.yml)

## What it does

- **Opening handshake.** Reads the HTTP/1.1 request, checks `Upgrade`, `Connection`, `Sec-WebSocket-Version: 13` and a valid `Sec-WebSocket-Key`, and answers `101 Switching Protocols` with the SHA-1 and base64 `Sec-WebSocket-Accept` value. A plain HTTP request gets `400`, and a version other than 13 gets `426` with `Sec-WebSocket-Version: 13`.
- **Framing.** Both length encodings, the 7 bit, 16 bit and 64 bit forms, in both directions. Client frames are unmasked with their key; server frames are never masked.
- **Control frames.** A ping is answered with a pong carrying the same payload, a pong clears the keepalive, and a close frame is echoed and the connection is closed.
- **Fragmentation.** Continuation frames are reassembled into one message, and a control frame injected between fragments is answered immediately without losing the message.
- **Text validation.** UTF-8 is validated as the fragments arrive, so a character split across two fragments is accepted and an invalid sequence closes the connection with `1007`.
- **Protocol rules.** A reserved bit, an undefined opcode, a fragmented or oversized control frame, an unmasked frame, a continuation with no message in progress, a second message while one is fragmented, and an invalid close payload all close the connection with `1002`. A message larger than the limit closes it with `1009`, decided from the length in the frame header before the payload is read.
- **Concurrency.** Every connection is handled on its own task, so a slow or vanished client does not stop the others.
- **Chat mode.** With `--chat`, text messages are broadcast to every other client instead of being echoed.

## Run it

```
dotnet run --project src/WebSocketServer
```

Options:

| Option | Default | Meaning |
| --- | --- | --- |
| `--host` | `127.0.0.1` | Address to listen on |
| `--port` | `9001` | Port to listen on, `0` lets the OS choose |
| `--chat` | off | Broadcast to every other client instead of echoing |
| `--max-message-size` | `1048576` | Largest frame or reassembled message, in bytes |
| `--ping-interval` | `30` | Seconds of idleness before the server pings, `0` disables keepalive |
| `--pong-timeout` | `10` | Seconds to wait for a pong before dropping the connection |

Poke at the handshake with curl:

```
curl -i -H "Connection: Upgrade" -H "Upgrade: websocket" \
  -H "Sec-WebSocket-Version: 13" -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" \
  http://localhost:9001/
```

That answers `101 Switching Protocols` with `Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=`. Without the headers it answers `400`, and with `Sec-WebSocket-Version: 8` it answers `426`.

For chat, start with `--chat` and open `www/chat.html` in two browser tabs.

## Tests

```
dotnet test
```

59 tests. The protocol ones use the examples from RFC 6455 directly: the masked `Hello` frame, the unmasking key, the accept key, the `81 05 48 65 6c 6c 6f` encoding. The rest drive the running server over a real socket with a small client written straight on top of TCP, so every byte on the wire is the test's:

- echo of text and binary, including a payload big enough for the 64 bit length
- a ping answered with a pong, an unsolicited pong ignored, a ping answered between two fragments
- fragmentation, and a character split across two fragments
- the closing handshake, and an empty close frame answered with `1000`
- a frame arriving one byte at a time
- a client that disappears mid frame while the next client is still served
- 20 clients at once
- every protocol error listed above, each asserted down to the close code and the connection ending
- a frame that claims to be over the limit while its payload never arrives
- chat broadcast, including a client leaving mid conversation
- keepalive pinging an idle client, dropping one that never answers, and keeping one that does

## Autobahn

`config/fuzzingclient.json` is set up for the conformance suite:

```
docker run -it --rm \
  -v "${PWD}/config:/config" \
  -v "${PWD}/reports:/reports" \
  --add-host=host.docker.internal:host-gateway \
  crossbario/autobahn-testsuite \
  wstest -m fuzzingclient -s /config/fuzzingclient.json
```

It covers sections 1 to 7 and 10, which is framing, pings and pongs, fragmentation, UTF-8 and auto-fragmentation, and leaves out the large payload performance cases and the compression extension.

## What it does not cover

- **Autobahn has not been run against this server.** Docker was not available on the machine it was written on, so the suite is wired up but the report has not been produced. The unit tests cover the same rules case by case, but that is not a substitute for the suite.
- **No `permessage-deflate`.** No extension is negotiated, and a frame with a reserved bit set is rejected, which is the correct answer while no extension is in play.
- **No TLS**, so `wss://` is not supported.
- **No subprotocol negotiation**, and the request path is ignored.
- **No static file serving**, so the chat page has to be opened from the file system.
