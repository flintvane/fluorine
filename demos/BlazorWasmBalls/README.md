# Fluorine balls on Blazor WebAssembly (canvas)

Each `Ball` has reactive `X`, `Y`, `Radius`, `Color` and `Label` registers. The page keeps the balls in a `ReactiveList<Ball>`.

Run: `dotnet run --project demos/BlazorWasmBalls`, then open http://127.0.0.1:5190. Drag a ball, add balls, and start the animation.

How the canvas follows the registers: after the first render, `Home` creates a `Reactor` on the injected scheduler
(`AddFluorine()` registers a `PuddleScheduler`) and adds a `draw` reaction. That reaction reads the list of balls and
every ball's `X`, `Y`, `Radius`, `Color` and `Label`, so any change to them runs it again. It copies the balls into a
snapshot and calls `ballsCanvas.draw` in `wwwroot/ballsCanvas.js` through `IJSInProcessRuntime.InvokeVoid`, which draws
synchronously. Blazor never renders the page again for a move: the canvas is painted by JavaScript only.

Dragging writes `ball.X` and `ball.Y` from the pointer events. **Animate** sets the `_animating` register; the `animate`
reaction then moves every ball (inside `Reaction.Pause`, so reading the positions it writes does not retrigger it) and calls `Reaction.RunAfter(16 ms)` to run again, and **Stop** clears it. All balls of one
step are moved in one reaction run, so their changes queue the `draw` reaction once: one canvas draw per step. The status
line (ball count and draw count) is written by the JavaScript helper, so it does not re-render the page either.

Later: a ball can stand for a reaction and arrows between balls for its listeners, to watch which reaction runs when.
The place to draw those arrows is marked in `ballsCanvas.js`.
