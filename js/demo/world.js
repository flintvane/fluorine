import * as THREE from "three";
import { Reaction, Reactor } from "../src/index.js";
import { HEIGHT, WIDTH } from "./ball.js";

const Y_AXIS = new THREE.Vector3(0, 1, 0);
const HEAD_LENGTH = 16;

/**
 * Orthographic stage. SVG y grows downward, so a ball at register y is drawn
 * at Three.js y = -y. The camera frames the 720×420 world exactly.
 * @param {HTMLElement} container
 */
export function mountStage(container) {
  const scene = new THREE.Scene();
  const camera = new THREE.OrthographicCamera(
    -WIDTH / 2,
    WIDTH / 2,
    HEIGHT / 2,
    -HEIGHT / 2,
    1,
    2200,
  );
  camera.position.set(WIDTH / 2, -HEIGHT / 2, 900);
  camera.lookAt(WIDTH / 2, -HEIGHT / 2, 0);
  camera.updateMatrixWorld();

  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false });
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  renderer.toneMapping = THREE.NoToneMapping;
  renderer.setClearColor(0xf7f3ea, 1);
  container.replaceChildren(renderer.domElement);

  const backdrop = backdropMesh();
  scene.add(backdrop);

  scene.add(new THREE.AmbientLight(0xffffff, 0.62 * Math.PI));

  const key = new THREE.DirectionalLight(0xfff4e6, 1.35 * Math.PI);
  key.position.set(WIDTH * 0.18, 180, 720);
  key.target.position.set(WIDTH / 2, -HEIGHT / 2, 0);
  scene.add(key, key.target);

  const fill = new THREE.DirectionalLight(0xd5e2f4, 0.48 * Math.PI);
  fill.position.set(WIDTH + 80, -HEIGHT - 40, 460);
  fill.target.position.set(WIDTH / 2, -HEIGHT / 2, 0);
  scene.add(fill, fill.target);

  const shadowTexture = radialShadowTexture();
  /** @type {THREE.Object3D[]} */
  const pickables = [];
  const pointer = new THREE.Vector2();
  const raycaster = new THREE.Raycaster();
  const canvas = renderer.domElement;

  let lastW = 0;
  let lastH = 0;
  function resize() {
    // #stage uses aspect-ratio, so the content box already matches the world.
    // Writing a height here would fire ResizeObserver again.
    const width = Math.max(1, Math.round(container.clientWidth));
    const height = Math.max(1, Math.round(container.clientHeight));
    if (width === lastW && height === lastH) return;
    lastW = width;
    lastH = height;
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.setSize(width, height, false);
    camera.updateProjectionMatrix();
    camera.updateMatrixWorld();
  }

  const observer = new ResizeObserver(() => resize());
  observer.observe(container);
  resize();

  function frame() {
    requestAnimationFrame(frame);
    renderer.render(scene, camera);
  }
  frame();

  /**
   * @param {PointerEvent | MouseEvent} event
   * @returns {import("./ball.js").Ball | null}
   */
  function pick(event) {
    const rect = canvas.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return null;
    const localX = event.clientX - rect.left;
    const localY = event.clientY - rect.top;
    if (localX < 0 || localY < 0 || localX > rect.width || localY > rect.height) return null;
    pointer.x = (localX / rect.width) * 2 - 1;
    pointer.y = -(localY / rect.height) * 2 + 1;
    raycaster.setFromCamera(pointer, camera);
    const hits = raycaster.intersectObjects(pickables, false);
    const ball = hits[0]?.object.userData.ball;
    return ball ?? null;
  }

  /**
   * Pointer position in SVG coordinates (y downward), using the same 1:1 frame
   * as the camera. Values outside the canvas are allowed so a drag can leave
   * the world, as it can in the SVG demo.
   * @param {PointerEvent | MouseEvent} event
   */
  function clientToSvg(event) {
    const rect = canvas.getBoundingClientRect();
    const width = rect.width || 1;
    const height = rect.height || 1;
    return {
      x: ((event.clientX - rect.left) / width) * WIDTH,
      y: ((event.clientY - rect.top) / height) * HEIGHT,
    };
  }

  return {
    scene,
    camera,
    renderer,
    canvas,
    pickables,
    shadowTexture,
    resize,
    pick,
    clientToSvg,
    dispose() {
      observer.disconnect();
      shadowTexture.dispose();
      backdrop.geometry.dispose();
      const material = backdrop.material;
      if (!Array.isArray(material)) {
        material.map?.dispose();
        material.dispose();
      }
      renderer.dispose();
    },
  };
}

/**
 * @param {import("./ball.js").Ball} ball
 * @param {{
 *   scene: THREE.Scene,
 *   scheduler: import("../src/scheduler.js").Scheduler,
 *   pickables: THREE.Object3D[],
 *   shadowTexture: THREE.Texture,
 *   note: (kind: string) => void,
 * }} api
 */
export function createBallView(ball, api) {
  const geometry = new THREE.SphereGeometry(1, 64, 48);
  const material = new THREE.MeshStandardMaterial({
    color: 0xffffff,
    roughness: 0.4,
    metalness: 0.05,
    emissive: 0x000000,
    emissiveIntensity: 0.07,
  });
  const mesh = new THREE.Mesh(geometry, material);
  mesh.userData.ball = ball;

  const labelCanvas = document.createElement("canvas");
  labelCanvas.width = 256;
  labelCanvas.height = 256;
  const labelTexture = canvasTexture(labelCanvas);
  const labelMaterial = new THREE.SpriteMaterial({
    map: labelTexture,
    transparent: true,
    depthTest: false,
    depthWrite: false,
  });
  const labelSprite = new THREE.Sprite(labelMaterial);
  labelSprite.renderOrder = 3;
  labelSprite.center.set(0.5, 0.5);

  const countCanvas = document.createElement("canvas");
  countCanvas.width = 128;
  countCanvas.height = 64;
  const countTexture = canvasTexture(countCanvas);
  const countMaterial = new THREE.SpriteMaterial({
    map: countTexture,
    transparent: true,
    depthTest: false,
    depthWrite: false,
  });
  const countSprite = new THREE.Sprite(countMaterial);
  countSprite.renderOrder = 4;
  countSprite.center.set(0.5, 0.5);

  const shadowMaterial = new THREE.SpriteMaterial({
    map: api.shadowTexture,
    transparent: true,
    depthWrite: false,
  });
  const shadow = new THREE.Sprite(shadowMaterial);
  shadow.center.set(0.5, 0.5);
  shadow.renderOrder = 0;

  for (const sprite of [labelSprite, countSprite, shadow]) sprite.raycast = () => {};

  const group = new THREE.Group();
  group.add(shadow, mesh, labelSprite, countSprite);
  api.pickables.push(mesh);

  const view = {
    ball,
    updates: 0,
    /** @type {import("../src/reactor.js").Reactor | null} */
    reactor: null,
    dispose() {
      view.reactor?.dispose();
      view.reactor = null;
      group.removeFromParent();
      const index = api.pickables.indexOf(mesh);
      if (index >= 0) api.pickables.splice(index, 1);
      geometry.dispose();
      material.dispose();
      labelTexture.dispose();
      labelMaterial.dispose();
      countTexture.dispose();
      countMaterial.dispose();
      shadowMaterial.dispose();
    },
  };

  /** Last painted strings, so a move does not repaint the letter. */
  let paintedLabel = "";
  let paintedCount = "";
  let paintedColor = "";

  function apply() {
    const x = ball.x.value;
    const y = ball.y.value;
    const radius = ball.radius.value;
    const color = ball.color.value;
    const label = ball.label.value;

    group.position.set(x, -y, 0);
    mesh.scale.setScalar(Math.max(radius, 0.001));
    if (paintedColor !== color) {
      paintedColor = color;
      material.color.set(color);
      material.emissive.set(color);
    }

    if (paintedLabel !== label) {
      paintedLabel = label;
      paintLabel(labelCanvas, label);
      labelTexture.needsUpdate = true;
    }
    const countText = view.updates > 0 ? String(view.updates) : "";
    if (paintedCount !== countText) {
      paintedCount = countText;
      paintCount(countCanvas, countText);
      countTexture.needsUpdate = true;
    }

    const glyph = Math.max(radius * 1.22, 16);
    labelSprite.position.set(0, 0, radius + 1);
    labelSprite.scale.set(glyph, glyph, 1);
    countSprite.position.set(0, radius + 18, radius + 2);
    countSprite.scale.set(46, 22, 1);
    shadow.position.set(radius * 0.14, -radius * 0.22, -4);
    shadow.scale.set(radius * 2.25, radius * 1.45, 1);
    group.updateMatrixWorld(true);
  }

  // The view is born inside the list reaction. Pause so those register reads
  // belong to this ball's reactor, not to the list reaction.
  Reaction.pause(() => apply());
  api.scene.add(group);

  const reactor = new Reactor(api.scheduler);
  view.reactor = reactor;
  reactor.add("ball", () => {
    view.updates += 1;
    try {
      apply();
    } finally {
      api.note("ball");
    }
  });
  return view;
}

/**
 * @param {import("./ball.js").Edge} edge
 * @param {{
 *   scene: THREE.Scene,
 *   scheduler: import("../src/scheduler.js").Scheduler,
 *   note: (kind: string) => void,
 * }} api
 */
export function createArrowView(edge, api) {
  const shaftGeometry = new THREE.CylinderGeometry(1.85, 1.85, 1, 24);
  shaftGeometry.translate(0, 0.5, 0);
  const headGeometry = new THREE.ConeGeometry(6.6, HEAD_LENGTH, 28);
  headGeometry.translate(0, HEAD_LENGTH / 2, 0);
  const material = new THREE.MeshStandardMaterial({
    color: 0x4c4c4c,
    roughness: 0.46,
    metalness: 0.12,
  });
  const shaft = new THREE.Mesh(shaftGeometry, material);
  const head = new THREE.Mesh(headGeometry, material);
  shaft.raycast = () => {};
  head.raycast = () => {};

  const group = new THREE.Group();
  group.add(shaft, head);
  const start = new THREE.Vector3();
  const end = new THREE.Vector3();
  const direction = new THREE.Vector3();

  const view = {
    edge,
    updates: 0,
    /** @type {import("../src/reactor.js").Reactor | null} */
    reactor: null,
    dispose() {
      view.reactor?.dispose();
      view.reactor = null;
      group.removeFromParent();
      shaftGeometry.dispose();
      headGeometry.dispose();
      material.dispose();
    },
  };

  function apply() {
    const x1 = edge.from.x.value;
    const y1 = edge.from.y.value;
    const r1 = edge.from.radius.value;
    const x2 = edge.to.x.value;
    const y2 = edge.to.y.value;
    const r2 = edge.to.radius.value;
    const dx = x2 - x1;
    const dy = y2 - y1;
    const distance = Math.hypot(dx, dy);
    // Same overlap rule as the SVG demo: no shaft when the balls meet.
    const visible = distance > r1 + r2 + 1;
    group.visible = visible;
    if (!visible) return;

    const inverse = 1 / distance;
    const ux = dx * inverse;
    const uy = dy * inverse;
    start.set(x1 + ux * r1, -(y1 + uy * r1), 0);
    end.set(x2 - ux * r2, -(y2 - uy * r2), 0);
    direction.copy(end).sub(start);
    const length = direction.length();
    if (!(length > 0.5)) {
      group.visible = false;
      return;
    }
    direction.multiplyScalar(1 / length);
    const headLen = Math.min(HEAD_LENGTH, length * 0.38);
    const shaftLen = Math.max(length - headLen, 0.05);
    group.position.copy(start);
    group.quaternion.setFromUnitVectors(Y_AXIS, direction);
    shaft.scale.set(1, shaftLen, 1);
    // Overlap the shaft slightly, and keep the tip on the target edge.
    const headScale = (headLen + 0.45) / HEAD_LENGTH;
    head.position.set(0, Math.max(shaftLen - 0.45, 0), 0);
    head.scale.set(1, headScale, 1);
    group.updateMatrixWorld(true);
  }

  Reaction.pause(() => apply());
  api.scene.add(group);

  const reactor = new Reactor(api.scheduler);
  view.reactor = reactor;
  reactor.add("arrow", () => {
    view.updates += 1;
    try {
      apply();
    } finally {
      api.note("arrow");
    }
  });
  return view;
}

/** @param {HTMLCanvasElement} canvas */
function canvasTexture(canvas) {
  const texture = new THREE.CanvasTexture(canvas);
  texture.colorSpace = THREE.SRGBColorSpace;
  texture.minFilter = THREE.LinearFilter;
  texture.magFilter = THREE.LinearFilter;
  texture.generateMipmaps = false;
  return texture;
}

/** @param {HTMLCanvasElement} canvas @param {string} text */
function paintLabel(canvas, text) {
  const ctx = canvas.getContext("2d");
  if (ctx == null) return;
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  const size = text.length <= 1 ? 168 : text.length === 2 ? 126 : 92;
  ctx.font = `700 ${size}px "Segoe UI", system-ui, sans-serif`;
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  const cx = canvas.width / 2;
  const cy = canvas.height / 2 + 4;
  ctx.fillStyle = "rgba(24, 18, 14, 0.92)";
  for (const ox of [-7, 0, 7]) {
    for (const oy of [-7, 0, 7]) {
      if (ox === 0 && oy === 0) continue;
      ctx.fillText(text, cx + ox, cy + oy);
    }
  }
  ctx.fillStyle = "#ffffff";
  ctx.fillText(text, cx, cy);
}

/** @param {HTMLCanvasElement} canvas @param {string} text */
function paintCount(canvas, text) {
  const ctx = canvas.getContext("2d");
  if (ctx == null) return;
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.font = `600 48px "Segoe UI", system-ui, sans-serif`;
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  ctx.fillStyle = "#2a241c";
  ctx.fillText(text, canvas.width / 2, canvas.height / 2 + 2);
}

function radialShadowTexture() {
  const canvas = document.createElement("canvas");
  canvas.width = 128;
  canvas.height = 128;
  const ctx = canvas.getContext("2d");
  if (ctx != null) {
    const gradient = ctx.createRadialGradient(64, 64, 6, 64, 64, 64);
    gradient.addColorStop(0, "rgba(48, 38, 24, 0.38)");
    gradient.addColorStop(0.5, "rgba(48, 38, 24, 0.14)");
    gradient.addColorStop(1, "rgba(48, 38, 24, 0)");
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, 128, 128);
  }
  return canvasTexture(canvas);
}

function backdropMesh() {
  const canvas = document.createElement("canvas");
  canvas.width = 16;
  canvas.height = 256;
  const ctx = canvas.getContext("2d");
  if (ctx != null) {
    const gradient = ctx.createLinearGradient(0, 0, 0, 256);
    gradient.addColorStop(0, "#fbf7ef");
    gradient.addColorStop(1, "#e4edf3");
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, 16, 256);
  }
  const texture = canvasTexture(canvas);
  const mesh = new THREE.Mesh(
    new THREE.PlaneGeometry(WIDTH + 4, HEIGHT + 4),
    new THREE.MeshBasicMaterial({ map: texture }),
  );
  mesh.position.set(WIDTH / 2, -HEIGHT / 2, -24);
  mesh.raycast = () => {};
  return mesh;
}
