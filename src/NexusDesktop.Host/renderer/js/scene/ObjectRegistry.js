// Maps config object types ("console", "metric", ...) to factories. Adding a new kind of object means writing one
// module that calls register(); nothing else in the renderer or host changes.
//
// factory(def, ctx) must return an instance:
//   object3d          THREE.Object3D placed by the SceneManager (position/rotation/scale come from the config)
//   pickables?        meshes that respond to the pointer
//   channels?         telemetry channels the object wants (WidgetManager subscribes)
//   onHover?(on)      pointer entered/left
//   onActivate?()     clicked; return a Promise or nothing. Objects with def.action run that action afterwards.
//   onActionResult?(result)  host's answer to the action
//   setData?(channel, value) new telemetry value (null = unavailable)
//   ambient?(dt, t)   subtle continuous animation, only called while ambient animation is allowed
//   dispose()         free GPU resources

const factories = new Map();

export function register(type, factory) {
  if (factories.has(type)) throw new Error(`object type '${type}' registered twice`);
  factories.set(type, factory);
}

export function create(def, ctx) {
  const f = factories.get(def.type) || factories.get('placeholder');
  return f(def, ctx);
}

export function types() { return [...factories.keys()]; }
