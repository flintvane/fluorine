import { Register } from "./register.js";

/**
 * True only for a plain {@link Register}. A collection that extends
 * `Register`, such as {@link import("./reactiveList.js").ReactiveList}, is not
 * plain: its `value` is a picture, and the collection itself is what callers use.
 * @param {unknown} value
 */
function isPlainRegister(value) {
  return value != null && /** @type {any} */ (value).constructor === Register;
}

/**
 * Wraps `obj` so that its plain {@link Register} properties read and write like
 * ordinary properties. Reading `obj.x` returns the register's value and, inside
 * a recording reaction, subscribes to it. Writing `obj.x = v` stores `v` in the
 * register and queues its readers when the value changed. Properties that are
 * not a plain register, including reactive collections, are returned as they are.
 *
 * The result is a proxy of `obj`, and the registers stay on `obj` itself.
 * @template {object} T
 * @param {T} obj
 * @returns {T}
 */
export function unwrap(obj) {
  if (obj == null || (typeof obj !== "object" && typeof obj !== "function")) {
    throw new TypeError("unwrap expects an object");
  }
  return new Proxy(obj, {
    get(target, prop, receiver) {
      const value = Reflect.get(target, prop, receiver);
      return isPlainRegister(value) ? value.value : value;
    },
    set(target, prop, value, receiver) {
      const current = Reflect.get(target, prop, receiver);
      if (isPlainRegister(current)) {
        current.value = value;
        return true;
      }
      return Reflect.set(target, prop, value, receiver);
    },
  });
}

/**
 * Base class for objects whose plain {@link Register} fields read and write
 * without `.value`. The constructor returns {@link unwrap} of the instance, so
 * fields assigned after `super()` in a subclass constructor are stored on the
 * instance and unwrapped on later access. Methods see the proxy as `this`.
 *
 * `instanceof` still works for the subclass and for `ReactiveObject`.
 */
export class ReactiveObject {
  /**
   * Wraps the new instance with {@link unwrap} so plain {@link Register} fields
   * read and write like ordinary properties.
   */
  constructor() {
    return unwrap(this);
  }
}
