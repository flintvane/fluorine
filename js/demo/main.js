import {
  ChangeKind,
  Reaction,
  Reactive,
  ReactiveList,
  Register,
  Reactor,
  Scheduler,
} from "../src/index.js";
import {
  Ball,
  Edge,
  HEIGHT,
  WIDTH,
  addedBallSpec,
  initialBalls,
  initialEdges,
} from "./ball.js";
import { createArrowView, createBallView, mountStage } from "./world.js";

const FRAME_MS = 16;

const scheduler = new Scheduler("balls");
Scheduler.default = scheduler;

const bootError = document.querySelector("#boot-error");
Reactive.unhandledException = (error) => {
  console.error(error);
  showBootError(error);
};

const stage = document.querySelector("#stage");
const statusEl = document.querySelector("#status");
const animateButton = document.querySelector("#animate");
const hudTotal = document.querySelector("#hud-total");
const hudBalls = document.querySelector("#hud-balls");
const hudArrows = document.querySelector("#hud-arrows");

if (
  !(stage instanceof HTMLElement)
  || !(statusEl instanceof HTMLElement)
  || !(animateButton instanceof HTMLButtonElement)
  || !(hudTotal instanceof HTMLElement)
  || !(hudBalls instanceof HTMLElement)
  || !(hudArrows instanceof HTMLElement)
) {
  throw new Error("Demo page is missing a required element.");
}

let world;
try {
  world = mountStage(stage);
} catch (error) {
  console.error(error);
  showBootError(error);
  throw error;
}
const balls = new ReactiveList();
const edges = new ReactiveList();

// The original six balls and six arrows are created once. Reset puts these same
// objects back, so their views (and the reactions that draw them) are kept
// instead of being disposed and rebuilt one scheduler turn at a time.
const startBalls = initialBalls();
const startEdges = initialEdges(startBalls);
const startPlaces = startBalls.map((ball) => ({
  x: ball.x.value,
  y: ball.y.value,
  vx: ball.vx,
  vy: ball.vy,
}));
const animating = new Register(false, { name: "animating" });

/** @type {Map<Ball, ReturnType<typeof createBallView>>} */
const ballViews = new Map();
/** @type {Map<Edge, ReturnType<typeof createArrowView>>} */
const edgeViews = new Map();

/** @type {import("../src/reactiveList.js").ListVersion | null} */
let previousBalls = null;
/** @type {import("../src/reactiveList.js").ListVersion | null} */
let previousEdges = null;

let added = 0;
/** @type {Ball | null} */
let dragged = null;
/** @type {{ ball: Ball, startX: number, startY: number, originX: number, originY: number } | null} */
let drag = null;

const counts = {
  structure: 0,
  animate: 0,
  status: 0,
  button: 0,
  ball: 0,
  arrow: 0,
};
let totalRuns = 0;
let hudSerial = 0;
const hudTick = new Register(0);

/**
 * Queues the HUD reaction. Writing the register does not subscribe the caller.
 * @param {keyof typeof counts} kind
 */
function note(kind) {
  counts[kind] += 1;
  totalRuns = counts.structure + counts.animate + counts.status
    + counts.button + counts.ball + counts.arrow;
  hudSerial += 1;
  hudTick.value = hudSerial;
}

const api = {
  scene: world.scene,
  scheduler,
  pickables: world.pickables,
  shadowTexture: world.shadowTexture,
  note,
};

const app = new Reactor(scheduler);

app.add("structure", () => {
  const ballPicture = balls.value;
  const edgePicture = edges.value;
  previousBalls = reconcile(
    ballPicture,
    previousBalls,
    ballViews,
    (ball) => createBallView(ball, api),
  );
  previousEdges = reconcile(
    edgePicture,
    previousEdges,
    edgeViews,
    (edge) => createArrowView(edge, api),
  );
  note("structure");
});

// Reads `animating` only. Positions are read inside pause, so a move does not
// schedule this reaction again; the next step is the delayed run.
app.add("animate", () => {
  const running = animating.value;
  if (!running) {
    note("animate");
    return;
  }
  Reaction.pause(() => {
    for (const ball of balls.value) stepBall(ball);
  });
  note("animate");
  Reaction.runAfter(FRAME_MS);
});

app.add("status", () => {
  const ballCount = balls.count;
  const edgeCount = edges.count;
  statusEl.textContent = `${ballCount} balls, ${edgeCount} arrows`;
  note("status");
});

app.add("animate-button", () => {
  const running = animating.value;
  animateButton.textContent = running ? "Stop" : "Animate";
  animateButton.classList.toggle("is-on", running);
  animateButton.setAttribute("aria-pressed", running ? "true" : "false");
  note("button");
});

app.add("hud", () => {
  hudTick.value;
  /** @type {{ label: string, updates: number, x: number, y: number }[]} */
  const ballRows = [];
  /** @type {{ label: string, updates: number }[]} */
  const arrowRows = [];
  Reaction.pause(() => {
    for (const [ball, view] of ballViews) {
      ballRows.push({
        label: ball.label.value,
        updates: view.updates,
        x: ball.x.value,
        y: ball.y.value,
      });
    }
    for (const [edge, view] of edgeViews) {
      arrowRows.push({
        label: `${edge.from.label.value}→${edge.to.label.value}`,
        updates: view.updates,
      });
    }
  });
  fillRows(hudBalls, ballRows, true);
  fillRows(hudArrows, arrowRows, false);
  hudTotal.textContent = `Total reaction runs: ${totalRuns} since load `
    + `(structure ${counts.structure}, animate ${counts.animate}, `
    + `balls ${counts.ball}, arrows ${counts.arrow}, `
    + `status ${counts.status}, button ${counts.button})`;
});

reset();

document.querySelector("#add")?.addEventListener("click", addBall);
document.querySelector("#remove")?.addEventListener("click", removeBall);
animateButton.addEventListener("click", () => {
  animating.value = !animating.value;
});
document.querySelector("#reset")?.addEventListener("click", reset);

world.canvas.addEventListener("pointerdown", onPointerDown);
window.addEventListener("pointermove", onPointerMove);
window.addEventListener("pointerup", onPointerUp);
window.addEventListener("pointercancel", onPointerUp);

/** Restores the six balls and six arrows, and stops the animation. */
function reset() {
  animating.value = false;
  drag = null;
  dragged = null;
  stage.classList.remove("dragging");
  added = 0;
  // Reactions do not run inline, so the structure reaction only sees the final
  // lists. Putting the same ball and edge objects back keeps their views.
  edges.clear();
  balls.clear();
  for (const ball of startBalls) balls.add(ball);
  for (const edge of startEdges) edges.add(edge);
  for (let index = 0; index < startBalls.length; index += 1) {
    const ball = startBalls[index];
    const place = startPlaces[index];
    ball.vx = place.vx;
    ball.vy = place.vy;
    ball.x.value = place.x;
    ball.y.value = place.y;
  }
}

function addBall() {
  added += 1;
  const picture = balls.value;
  const previous = picture.count > 0 ? picture.at(picture.count - 1) : null;
  const spec = addedBallSpec(added, picture.count);
  const ball = new Ball(spec.x, spec.y, spec.radius, spec.color, spec.label, spec.vx, spec.vy);
  balls.add(ball);
  if (previous != null) edges.add(new Edge(previous, ball));
}

/** Drops the last ball and every arrow that touches it. */
function removeBall() {
  const picture = balls.value;
  if (picture.count === 0) return;
  const last = picture.at(picture.count - 1);
  const doomed = [];
  for (const edge of edges.value) {
    if (edge.from === last || edge.to === last) doomed.push(edge);
  }
  for (const edge of doomed) edges.remove(edge);
  if (dragged === last) {
    drag = null;
    dragged = null;
    stage.classList.remove("dragging");
  }
  balls.remove(last);
}

/**
 * One animation step. Bounces off the world edges. A grabbed ball stays put.
 * @param {Ball} ball
 */
function stepBall(ball) {
  if (ball === dragged) return;
  const radius = ball.radius.value;
  let x = ball.x.value + ball.vx;
  let y = ball.y.value + ball.vy;
  if (x < radius) {
    x = radius;
    ball.vx = -ball.vx;
  } else if (x > WIDTH - radius) {
    x = WIDTH - radius;
    ball.vx = -ball.vx;
  }
  if (y < radius) {
    y = radius;
    ball.vy = -ball.vy;
  } else if (y > HEIGHT - radius) {
    y = HEIGHT - radius;
    ball.vy = -ball.vy;
  }
  ball.x.value = x;
  ball.y.value = y;
}

/** @param {PointerEvent} event */
function onPointerDown(event) {
  if (event.button !== 0) return;
  const ball = world.pick(event);
  if (ball == null) return;
  const point = world.clientToSvg(event);
  dragged = ball;
  drag = {
    ball,
    startX: ball.x.value,
    startY: ball.y.value,
    originX: point.x,
    originY: point.y,
  };
  stage.classList.add("dragging");
  try {
    world.canvas.setPointerCapture(event.pointerId);
  } catch {
    // Synthetic events and some browsers refuse capture. Window listeners still track the drag.
  }
  event.preventDefault();
}

/** @param {PointerEvent} event */
function onPointerMove(event) {
  if (drag == null) {
    stage.classList.toggle("over-ball", world.pick(event) != null);
    return;
  }
  const point = world.clientToSvg(event);
  drag.ball.x.value = drag.startX + (point.x - drag.originX);
  drag.ball.y.value = drag.startY + (point.y - drag.originY);
}

function onPointerUp() {
  if (drag == null && dragged == null) return;
  drag = null;
  dragged = null;
  stage.classList.remove("dragging");
}

/**
 * Keeps `views` aligned with `picture`.
 * `diff` is the whole-list change list. An insert in the middle is reported as
 * `updated` rows plus an `added` tail, so a ball that only shifted index is in
 * both the removed set and the added set and keeps its view.
 * @template T, V
 * @param {import("../src/reactiveList.js").ListVersion} picture
 * @param {import("../src/reactiveList.js").ListVersion | null} previous
 * @param {Map<T, V>} views
 * @param {(item: T) => V} create
 * @returns {import("../src/reactiveList.js").ListVersion}
 */
function reconcile(picture, previous, views, create) {
  const changes = picture.diff(previous);
  /** @type {Set<T>} */
  const removed = new Set();
  /** @type {T[]} */
  const added = [];
  for (const change of changes) {
    if (change.kind === ChangeKind.removed) {
      removed.add(change.value);
    } else if (change.kind === ChangeKind.added) {
      added.push(change.value);
    } else if (change.kind === ChangeKind.updated) {
      removed.add(change.previous);
      added.push(change.value);
    }
  }
  const addedSet = new Set(added);
  for (const item of removed) {
    if (addedSet.has(item)) continue;
    const view = views.get(item);
    if (view == null) continue;
    disposeView(view);
    views.delete(item);
  }
  for (const item of added) {
    if (!views.has(item)) views.set(item, create(item));
  }

  const live = new Set();
  for (const item of picture) {
    live.add(item);
    if (!views.has(item)) views.set(item, create(item));
  }
  for (const [item, view] of [...views]) {
    if (live.has(item)) continue;
    disposeView(view);
    views.delete(item);
  }

  const ordered = new Map();
  for (const item of picture) {
    const view = views.get(item);
    if (view != null) ordered.set(item, view);
  }
  views.clear();
  for (const [item, view] of ordered) views.set(item, view);
  return picture;
}

/** @param {{ dispose: () => void }} view */
function disposeView(view) {
  view.dispose();
}

/**
 * @param {HTMLElement} list
 * @param {{ label: string, updates: number, x?: number, y?: number }[]} rows
 * @param {boolean} withPlace
 */
function fillRows(list, rows, withPlace) {
  const items = [...list.children];
  while (items.length > rows.length) {
    const extra = items.pop();
    extra?.remove();
  }
  for (let index = 0; index < rows.length; index += 1) {
    const row = rows[index];
    let item = items[index];
    if (!(item instanceof HTMLElement)) {
      item = document.createElement("li");
      const name = document.createElement("span");
      name.className = "hud-name";
      const count = document.createElement("span");
      count.className = "hud-count";
      const where = document.createElement("span");
      where.className = "hud-where";
      item.append(name, count, where);
      list.append(item);
    }
    const name = item.querySelector(".hud-name");
    const count = item.querySelector(".hud-count");
    const where = item.querySelector(".hud-where");
    if (name) name.textContent = row.label;
    if (count) count.textContent = String(row.updates);
    if (where) {
      where.textContent = withPlace && row.x != null && row.y != null
        ? `${Math.round(row.x)}, ${Math.round(row.y)}`
        : "";
    }
    item.dataset.label = row.label;
    item.dataset.updates = String(row.updates);
    if (row.x != null) item.dataset.x = String(row.x);
    if (row.y != null) item.dataset.y = String(row.y);
  }
}

/** @param {unknown} error */
function showBootError(error) {
  if (!(bootError instanceof HTMLElement)) return;
  bootError.hidden = false;
  const text = error instanceof Error ? error.message : String(error);
  bootError.textContent = text;
}
