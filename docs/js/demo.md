[← Reactive collections](collections.md) · [Topics](../index.md)

# 7. Browser demo: Three.js balls and arrows

The `js/demo/` folder contains a standalone browser demo that drives a Three.js scene with Fluorine registers, `ReactiveObject`, `ReactiveList`, and timed reactions. There is no build step and no package to install; Three.js is loaded from a CDN.

## Running the demo

From the repository root:

```bash
node js/demo/server.mjs
```

Then open the URL printed by the server (default `http://127.0.0.1:8080/`). To use another port, pass it as the first argument or set `PORT`:

```bash
node js/demo/server.mjs 8090
```

The server listens on localhost only and serves the `js/` directory so the browser can import `../src/index.js` directly as an ES module.

## What it demonstrates

The stage is a 720×420 orthographic Three.js scene starting with six balls (A to F) and six directed arrows (A→B, A→C, B→D, C→D, D→E, E→F).

- **`Ball extends ReactiveObject`** (`js/demo/ball.js`): drawn properties (`x`, `y`, `radius`, `color`, `label`) are `Register` fields accessed without `.value`. Velocity (`vx`, `vy`) is plain data so updating speed does not schedule reactions.
- **Fine-grained updates:** dragging a ball writes its `x` and `y` registers. Only that ball's mesh reaction and the reactions for arrows connected to it run. A small counter above each ball and in the side panel shows how many times each reaction has run.
- **Reactive collections:** the lists of balls and arrows are stored in `ReactiveList` instances. **Add ball**, **Remove ball**, and **Reset** update those lists, and scene reactions add or remove Three.js meshes to match.
- **Conditional animation loop:** **Animate** / **Stop** toggles a boolean `Register`. One reaction reads that register, steps every ball (except the one currently dragged), bounces them off the stage walls, and schedules the next frame with `Reaction.runAfter(16)`. When the flag flips to `false`, no timer is queued.

[← Reactive collections](collections.md) · [Topics](../index.md)
