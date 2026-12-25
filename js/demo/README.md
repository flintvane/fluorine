# Three.js balls and arrows

A standalone page for the JavaScript port. There is no build step and no package to install. The page imports the library as an ES module and loads Three.js from a CDN, so the browser needs network access the first time the page opens.

## Run

From the repository root:

```
node js/demo/server.mjs
```

Then open the URL the process prints. The default is http://127.0.0.1:8080/ . The server listens on localhost only and serves the `js/` folder, which is why `../src/index.js` resolves.

To use another port, pass it as the first argument or set `PORT`. The argument wins when both are set.

```
node js/demo/server.mjs 8090
```

A request for `/` redirects to `/demo/`.

## What it shows

The world is 720×420, the same rectangle as the SVG demo. It starts with six balls, A to F, and the arrows A→B, A→C, B→D, C→D, D→E, and E→F.

Balls are shaded spheres with a letter on the front and a small count above them. That count is how often that ball's own reaction has run. Arrows are a cylinder and a cone from the edge of the source ball to the edge of the target. An arrow is hidden when the balls overlap.

- **Add ball** places the next ball the way the SVG demo does, and adds an arrow from the previous ball.
- **Remove ball** drops the last ball and every arrow that touches it.
- **Animate** / **Stop** follows a boolean register. While it is true, one reaction moves every ball (except the one under the pointer) and bounces it off the edges, then runs again after 16 ms. While it is false, nothing queues the next step.
- **Reset** restores the original six balls and six arrows and stops the animation.

Drag a ball to write its x and y registers. Only that ball's mesh, and the arrows connected to it, update. The side panel lists each ball's update count, each arrow's update count, and the total number of reaction runs.
