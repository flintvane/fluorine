# Fluorine balls on Blazor WebAssembly (canvas and SVG)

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

## Two pages

- `/` is the canvas version described above: one drawing reaction repaints the whole canvas through JavaScript.
- `/svg` is an SVG version with no JavaScript. Each ball (`SvgBall`) and each arrow (`SvgArrow`) is drawn inside its own `<AutoRender>`, so changing one ball's `X` or `Y` re-renders only that ball and the arrows that touch it. The small number above each ball counts how often that ball has been rendered. The page starts with six balls `A` to `F` and the arrows `A -> B`, `A -> C`, `B -> D`, `C -> D`, `D -> E` and `E -> F`. Dragging uses the difference in client coordinates since the pointer went down, so it does not depend on which SVG child is under the pointer. **Add ball** adds a ball with an arrow from the previous ball, **Animate** / **Stop** works as on the canvas, and **Reset** restores the six balls and their arrows. Because a pointer move on the `<svg>` re-renders the page, `SvgBall` and `SvgArrow` skip re-renders caused by their parent (`ShouldRender`); their own `<AutoRender>` still updates them.
