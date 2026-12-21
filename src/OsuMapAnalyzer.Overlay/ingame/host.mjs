// Draws the analyzer's panel inside the game's own frame.
//
// A separate window cannot be shown over a game that owns the screen (osu!stable in fullscreen), so for that
// case the panel is handed to asdf-overlay (https://github.com/storycraft/asdf-overlay, MIT OR Apache-2.0),
// the library tosu's in-game overlay uses: it loads its DLL into the game, and the DLL draws a texture on
// top of every frame the game presents. Unlike the rest of this program this is not read-only towards the
// game, which is why it only runs when the overlay was started with --in-game.
//
// The overlay program starts this with the game's process id and talks to it over the standard streams:
//
//   stdin   binary messages: one byte for the kind, four bytes (little endian) for the payload's length,
//           then the payload.
//             1 frame   x, y, width, height (int32 each), then width * height * 4 bytes of BGRA with straight
//                       alpha (colour not multiplied by it: every renderer in the library blends with
//                       source alpha): show this picture with its top-left corner at (x, y) in the game's
//                       client area
//             2 clear   show nothing
//             3 quit    remove the picture, disconnect and exit
//   stdout  one JSON object per line: {"event": "attached" | "surface" | "surface-gone" | "drawn" |
//           "failed" | "error" | "disconnected", ...}
//   stderr  anything else worth a line in the overlay's log
//
// Only the newest frame matters: one that arrives while another is still being sent replaces whatever was
// waiting. When stdin closes (the overlay program is gone) this exits too.

import process from 'node:process';
import core from '@asdf-overlay/core';

const { Overlay, OverlaySurface, defaultDllDir } = core;

const message_frame = 1;
const message_clear = 2;
const message_quit = 3;

const header_length = 5;
const frame_header_length = 16;

const args = process.argv.slice(2);
const pid = Number(args.find(a => !a.startsWith('--')));
const dryRun = args.includes('--dry-run');
const trace = args.includes('--trace');
const timeout = Number(option('--timeout') ?? 15000);

if (!Number.isInteger(pid) || pid <= 0) {
  process.stderr.write('usage: node host.mjs <game process id> [--timeout <ms>] [--trace] [--dry-run]\n');
  process.exit(64);
}

function option(name) {
  const index = args.indexOf(name);
  return index >= 0 && index + 1 < args.length ? args[index + 1] : undefined;
}

function emit(event, fields = {}) {
  process.stdout.write(JSON.stringify({ event, ...fields }) + '\n');
}

function describe(error) {
  return error instanceof Error ? error.message : String(error);
}

/** The connection to the DLL in the game; null until attached. */
let overlay = null;

/** What the game presents to, by id: { id, width, height, info, texture, x, y }. */
const surfaces = new Map();

/** The surface the panel is drawn on: the game's largest. */
let current = null;

/** The picture on show, kept so that it can be drawn again when the game makes a new surface. */
let lastFrame = null;

/** The newest thing asked for while another request is still on its way to the game. */
let waiting = null;
let busy = false;
let closing = false;

function submit(operation) {
  waiting = operation;
  void pump();
}

async function pump() {
  if (busy || overlay == null)
    return;

  busy = true;

  try {
    while (waiting != null && !closing) {
      const operation = waiting;
      waiting = null;

      try {
        await perform(operation);
      } catch (error) {
        emit('error', { message: describe(error), during: operation.kind });
      }
    }
  } finally {
    busy = false;
  }
}

async function perform(operation) {
  if (operation.kind === 'clear') {
    lastFrame = null;

    if (current != null)
      await overlay.updateHandle(current.id, { type: 'None' });

    // The library only hands out a texture's handle when it makes the texture, and keeps writing later
    // pictures of the same size into it. The game has just let go of that texture, so it must be dropped
    // here as well: otherwise the next picture of that size would go into a texture nobody shows.
    for (const surface of surfaces.values())
      surface.texture?.clear();

    emit('drawn', { nothing: true });
    return;
  }

  lastFrame = operation;

  // Without a surface the game has not presented a frame since the DLL went in (it is minimised, or still
  // starting). The picture is drawn as soon as one turns up.
  if (current == null)
    return;

  const surface = current;

  surface.texture ??= new OverlaySurface(surface.info.gpuId, surface.info.keyedMutex);

  // Null when the texture the game already has was reused and only its content changed.
  const update = surface.texture.updateBitmap(operation.width, operation.pixels);

  // The game remembers the position; while a fade sends picture after picture it is not repeated.
  if (surface.x !== operation.x || surface.y !== operation.y) {
    await overlay.setPosition(surface.id, operation.x, operation.y);
    surface.x = operation.x;
    surface.y = operation.y;
  }

  if (update != null)
    await overlay.updateHandle(surface.id, update);

  emit('drawn', {
    x: operation.x,
    y: operation.y,
    width: operation.width,
    height: operation.height,
    surface: surface.id.toString(),
    newTexture: update != null,
  });
}

function chooseSurface() {
  let best = null;

  for (const surface of surfaces.values()) {
    if (best == null || surface.width * surface.height >= best.width * best.height)
      best = surface;
  }

  const changed = best !== current;
  current = best;

  // A new surface starts out empty: put the picture back.
  if (changed && current != null && lastFrame != null && waiting == null)
    submit(lastFrame);
}

function listen(events) {
  events.on('surface_added', (id, width, height, info) => {
    surfaces.set(id, { id, width, height, info, texture: null, x: null, y: null });
    emit('surface', { id: id.toString(), width, height, kind: info.ty.type });
    chooseSurface();
  });

  events.on('surface_resized', (id, width, height) => {
    const surface = surfaces.get(id);

    if (surface != null) {
      surface.width = width;
      surface.height = height;
    }

    emit('surface', { id: id.toString(), width, height, resized: true });
    chooseSurface();
  });

  events.on('surface_destroyed', (id) => {
    surfaces.delete(id);
    emit('surface-gone', { id: id.toString() });
    chooseSurface();
  });

  events.on('error', error => emit('error', { message: describe(error), during: 'connection' }));

  // The game closed, or something else took the connection down.
  events.on('disconnected', () => {
    emit('disconnected');
    process.exit(0);
  });

  if (trace)
    events.on('tracing_event', (metadata, message) => process.stderr.write(`[dll ${metadata.level}] ${message ?? ''}\n`));
}

async function shutdown() {
  if (closing)
    return;

  closing = true;

  try {
    if (overlay != null && current != null)
      await overlay.updateHandle(current.id, { type: 'None' });
  } catch {
    // The game may be gone already.
  }

  try {
    overlay?.detach();
  } catch {
    // Already disconnected.
  }

  process.exit(0);
}

function handle(kind, payload) {
  if (kind === message_frame) {
    if (payload.length < frame_header_length) {
      emit('error', { message: 'a frame message was too short', during: 'reading' });
      return;
    }

    const x = payload.readInt32LE(0);
    const y = payload.readInt32LE(4);
    const width = payload.readInt32LE(8);
    const height = payload.readInt32LE(12);
    const pixels = payload.subarray(frame_header_length);

    if (width <= 0 || height <= 0 || pixels.length !== width * height * 4) {
      emit('error', { message: `a frame of ${width}x${height} came with ${pixels.length} bytes`, during: 'reading' });
      return;
    }

    submit({ kind: 'frame', x, y, width, height, pixels });
  } else if (kind === message_clear)
    submit({ kind: 'clear' });
  else if (kind === message_quit)
    void shutdown();
  else
    emit('error', { message: `unknown message kind ${kind}`, during: 'reading' });
}

let chunks = [];
let buffered = 0;

function read(chunk) {
  chunks.push(chunk);
  buffered += chunk.length;

  while (buffered >= header_length) {
    // A picture arrives in many pieces. They are only joined once all of it is there (joining them as they
    // come would copy the first piece ten times over), unless the header itself is split across two.
    if (chunks[0].length < header_length)
      chunks = [Buffer.concat(chunks)];

    const length = chunks[0].readUInt32LE(1);

    if (buffered < header_length + length)
      return;

    const all = chunks.length > 1 ? Buffer.concat(chunks) : chunks[0];
    const kind = all.readUInt8(0);
    const rest = all.subarray(header_length + length);
    chunks = rest.length > 0 ? [rest] : [];
    buffered = rest.length;

    handle(kind, all.subarray(header_length, header_length + length));
  }
}

/** Stands in for the game with --dry-run, to try the message handling without touching any process. */
function pretendOverlay() {
  const { EventEmitter } = core.Overlay;
  const events = new EventEmitter();

  return {
    event: events,
    updateHandle: async (id, update) => process.stderr.write(`[dry run] updateHandle(${id}, ${JSON.stringify(update)})\n`),
    setPosition: async (id, x, y) => process.stderr.write(`[dry run] setPosition(${id}, ${x}, ${y})\n`),
    detach: () => process.stderr.write('[dry run] detach()\n'),
    start: () => events.emit('surface_added', 1n, 1920, 1080, { ty: { type: 'Opengl', windowId: 1 }, gpuId: { low: 0, high: 0 }, keyedMutex: false }),
  };
}

process.stdin.on('data', read);
process.stdin.on('end', () => void shutdown());
process.stdin.on('error', () => void shutdown());

try {
  if (dryRun) {
    const pretend = pretendOverlay();
    listen(pretend.event);
    overlay = pretend;
    emit('attached', { pid, dryRun: true });
    pretend.start();

    // No graphics device is needed to try the messages: stand in for the texture as well. Like the real
    // one it only hands out a handle for a picture of a new size, or for the first one after clear().
    for (const surface of surfaces.values()) {
      let size = null;

      surface.texture = {
        updateBitmap: (width, data) => {
          const wanted = `${width}x${data.length / 4 / width}`;

          if (wanted === size)
            return null;

          size = wanted;
          return { type: 'Kmt', field0: data.length / 4 / width };
        },
        clear: () => { size = null; },
      };
    }
  } else {
    const attached = await Overlay.attach(defaultDllDir(), pid, timeout);
    listen(attached.event);
    overlay = attached;
    emit('attached', { pid });
  }

  // Whatever was asked for while attaching.
  void pump();
} catch (error) {
  emit('failed', { message: describe(error) });
  process.exit(2);
}
