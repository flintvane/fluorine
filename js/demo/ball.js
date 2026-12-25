import { Register } from "../src/index.js";

/** World size, in the same pixels as the SVG demo. */
export const WIDTH = 720;
export const HEIGHT = 420;

/** Colours used by "Add ball", in the same order as the SVG demo. */
export const PALETTE = [
  "#4e79a7",
  "#f28e2b",
  "#e15759",
  "#76b7b2",
  "#59a14f",
  "#edc948",
  "#b07aa1",
  "#ff9da7",
];

function unwrap(obj) {
  return new Proxy(obj, {
    get(target, prop, receiver) {
      const value = Reflect.get(target, prop, receiver);
      return value instanceof Register ? value.value : value;
    },
    set(target, prop, value, receiver) {
      const current = Reflect.get(target, prop, receiver);
      if (current instanceof Register) {
        current.value = value;
        return true;
      }
      return Reflect.set(target, prop, value, receiver);
    }
  });
}

/**
 * One ball. The drawn properties are registers. Speed is plain data: it is not
 * drawn, and writing it does not schedule a reaction.
 */
export class Ball {
  /**
   * @param {number} x
   * @param {number} y
   * @param {number} radius
   * @param {string} color
   * @param {string} label
   * @param {number} [vx]
   * @param {number} [vy]
   */
  constructor(x, y, radius, color, label, vx = 0, vy = 0) {
    this.x = new Register(x, { name: "x" });
    this.y = new Register(y, { name: "y" });
    this.radius = new Register(radius, { name: "radius" });
    this.color = new Register(color, { name: "color" });
    this.label = new Register(label, { name: "label" });
    this.vx = vx;
    this.vy = vy;
    return unwrap(this)
  }
}

/** A directed arrow from one ball to another. */
export class Edge {
  /**
   * @param {Ball} from
   * @param {Ball} to
   */
  constructor(from, to) {
    this.from = from;
    this.to = to;
  }
}

/** The six balls A to F, with the speeds from the SVG demo. */
export function initialBalls() {
  return [
    new Ball(110, 110, 32, "#4e79a7", "A", 2.1, 1.3),
    new Ball(290, 90, 26, "#f28e2b", "B", -1.7, 2.0),
    new Ball(170, 300, 28, "#76b7b2", "C", -2.3, -1.2),
    new Ball(370, 280, 34, "#59a14f", "D", 1.9, 1.6),
    new Ball(520, 130, 36, "#e15759", "E", 1.4, -1.9),
    new Ball(610, 310, 24, "#b07aa1", "F", -1.5, -2.2),
  ];
}

/**
 * Arrows A→B, A→C, B→D, C→D, D→E, E→F.
 * @param {readonly Ball[]} balls Balls A to F, in that order.
 */
export function initialEdges(balls) {
  const [a, b, c, d, e, f] = balls;
  return [
    new Edge(a, b),
    new Edge(a, c),
    new Edge(b, d),
    new Edge(c, d),
    new Edge(d, e),
    new Edge(e, f),
  ];
}

/**
 * Where "Add ball" puts the next ball. `added` is how many times the button
 * has been used since the last reset, starting at 1. `existingCount` is the
 * number of balls before this one is inserted. Matches the SVG demo.
 * @param {number} added
 * @param {number} existingCount
 */
export function addedBallSpec(added, existingCount) {
  const x = 60 + (added * 97) % (WIDTH - 120);
  const y = 60 + (added * 61) % (HEIGHT - 120);
  const color = PALETTE[(added - 1) % PALETTE.length];
  const vx = (added % 2 === 0 ? 1 : -1) * (1.2 + (added % 3) * 0.5);
  const vy = (added % 3 === 0 ? 1 : -1) * (1.1 + (added % 2) * 0.7);
  return {
    x,
    y,
    radius: 28,
    color,
    label: String(existingCount + 1),
    vx,
    vy,
  };
}
