// ============================================================================
// Pi .NET JavaScript extension host — prelude
// ============================================================================
//
// Loaded into every extension engine before any extension module. It provides:
//
//   - the globals a Node-hosted extension expects (console / process / Buffer /
//     timers / URL / TextEncoder),
//   - the callback registry the host uses to call back into JavaScript,
//   - `__pi_make_api`, which builds the `pi` object an extension's default
//     export receives. Every method turns into one `__piHost.call(...)` round
//     trip, so the host owns all state and the JavaScript side stays stateless.
//
// Everything here is plain ES5-ish on purpose: the file is evaluated by Jint
// directly (no transpile step), and it must not rely on host-specific syntax.

(function () {
  "use strict";

  var host = globalThis.__piHost;

  // ------------------------------------------------------------------ errors

  globalThis.__pi_call_error = function (message) {
    var error = new Error(message);
    error.name = "PiHostError";
    error.__pi_host_error = true;
    return error;
  };

  globalThis.__pi_describe = function (value) {
    if (value === null || value === undefined) return String(value);
    if (typeof value === "string") return value;
    if (value instanceof Error) return value.name + ": " + value.message;
    try {
      return JSON.stringify(value);
    } catch (_) {
      return String(value);
    }
  };

  // -------------------------------------------------------- callback registry

  var callbacks = new Map();
  var nextCallbackId = 0;

  globalThis.__pi_register_callback = function (fn) {
    if (typeof fn !== "function") throw new TypeError("Expected a function");
    var id = String(++nextCallbackId);
    callbacks.set(id, fn);
    return id;
  };

  globalThis.__pi_release_callback = function (id) {
    callbacks.delete(String(id));
  };

  globalThis.__pi_invoke_callback = function (id, args) {
    var fn = callbacks.get(String(id));
    if (fn === undefined) throw new Error("Unknown extension callback " + id);
    return fn.apply(undefined, args === undefined || args === null ? [] : args);
  };

  // ---------------------------------------------------------------- host call

  globalThis.__pi_call = function (method, payload) {
    var argsJson = payload === undefined ? "" : JSON.stringify(payload);
    var raw = host.call(String(method), argsJson === undefined ? "" : argsJson);
    if (raw === null || raw === undefined || raw === "") return undefined;
    return JSON.parse(raw);
  };

  // ---------------------------------------------------------------- timers
  //
  // Extensions expect a real event loop. The host drives it: after every
  // callback it fires due timers and pumps promise continuations, so a timer is
  // due when its virtual deadline (measured against Date.now) has passed.

  var timers = new Map();
  var nextTimerId = 0;

  globalThis.setTimeout = function (fn) {
    var args = Array.prototype.slice.call(arguments, 2);
    var delay = Number(arguments[1]) || 0;
    var id = ++nextTimerId;
    timers.set(id, { fn: fn, args: args, at: Date.now() + delay, interval: 0 });
    return id;
  };

  globalThis.setInterval = function (fn) {
    var args = Array.prototype.slice.call(arguments, 2);
    var delay = Number(arguments[1]) || 0;
    var id = ++nextTimerId;
    timers.set(id, { fn: fn, args: args, at: Date.now() + delay, interval: Math.max(delay, 1) });
    return id;
  };

  globalThis.clearTimeout = function (id) {
    timers.delete(id);
  };

  globalThis.clearInterval = globalThis.clearTimeout;

  globalThis.setImmediate = function (fn) {
    var args = Array.prototype.slice.call(arguments, 1);
    return globalThis.setTimeout.apply(undefined, [fn, 0].concat(args));
  };

  globalThis.__pi_pending_timers = function () {
    return timers.size;
  };

  /** Fire every timer whose deadline has passed. Returns how many ran. */
  globalThis.__pi_fire_timers = function () {
    var now = Date.now();
    var due = [];
    timers.forEach(function (timer, id) {
      if (timer.at <= now) due.push(id);
    });
    var ran = 0;
    for (var i = 0; i < due.length; i++) {
      var id = due[i];
      var timer = timers.get(id);
      if (timer === undefined) continue;
      if (timer.interval > 0) timer.at = now + timer.interval;
      else timers.delete(id);
      ran++;
      try {
        timer.fn.apply(undefined, timer.args);
      } catch (error) {
        host.log("error", "timer callback threw: " + __pi_describe(error));
      }
    }
    return ran;
  };

  globalThis.queueMicrotask = function (fn) {
    Promise.resolve().then(fn);
  };

  // --------------------------------------------------------- dynamic import
  //
  // Babel rewrites `import(specifier)` to `__pi_dynamic_import(specifier, __dirname)`
  // so Jint's own (disabled) module loader is never invoked. The host starts (or
  // reuses) the target module and hands back a promise that resolves to its namespace
  // once the module's top-level `await` has finished. It never blocks inside a
  // microtask: Jint's job queue refuses to drain re-entrantly while a job is running,
  // and the outer host entry point's promise pump drives everything to settlement.

  globalThis.__pi_to_namespace = function (value) {
    if (value !== null && value !== undefined
        && (typeof value === "object" || typeof value === "function")) {
      if (value.__esModule) return value;
      var ns = { default: value };
      Object.keys(value).forEach(function (key) {
        if (key !== "default") ns[key] = value[key];
      });
      return ns;
    }
    return { default: value };
  };

  globalThis.__pi_dynamic_import = function (specifier, fromDir) {
    return host.importModule(String(specifier), String(fromDir));
  };

  globalThis.__pi_import_rejected = function (message) {
    return Promise.reject(new Error(message));
  };

  globalThis.__pi_import_from_module = function (moduleObject, completion) {
    return Promise.resolve(completion === null ? undefined : completion).then(function () {
      return __pi_to_namespace(moduleObject.exports);
    });
  };

  globalThis.__pi_import_value = function (value) {
    return Promise.resolve(__pi_to_namespace(value));
  };

  /**
   * Settlement box: the host hands a value (usually a promise) here and then
   * pumps `ProcessTasks()` plus due timers until `done` flips. Promises are the
   * only way an `async` extension factory can hand control back mid-run, and the
   * host has no event loop of its own.
   */
  globalThis.__pi_track = function () {
    var box = { done: false, ok: false, value: undefined };
    box.settle = function (value) {
      if (value !== null && value !== undefined && typeof value.then === "function") {
        value.then(
          function (resolved) { box.done = true; box.ok = true; box.value = resolved; },
          function (error) { box.done = true; box.ok = false; box.value = error; });
      } else {
        box.done = true;
        box.ok = true;
        box.value = value;
      }
      return box;
    };
    return box;
  };

  if (typeof globalThis.process === "undefined") globalThis.process = {};
  globalThis.process.nextTick = function (fn) {
    var args = Array.prototype.slice.call(arguments, 1);
    Promise.resolve().then(function () {
      fn.apply(undefined, args);
    });
  };

  // ---------------------------------------------------------------- console

  function emit(level, args) {
    var parts = [];
    for (var i = 0; i < args.length; i++) parts.push(__pi_describe(args[i]));
    host.log(level, parts.join(" "));
  }

  globalThis.console = {
    log: function () { emit("log", arguments); },
    info: function () { emit("info", arguments); },
    warn: function () { emit("warn", arguments); },
    error: function () { emit("error", arguments); },
    debug: function () { emit("debug", arguments); },
    trace: function () { emit("trace", arguments); },
    group: function () { emit("log", arguments); },
    groupEnd: function () {},
    time: function () {},
    timeEnd: function () {},
    assert: function (condition) {
      if (!condition) emit("error", Array.prototype.slice.call(arguments, 1));
    },
  };

  // ---------------------------------------------------------------- process

  var env = {};
  try {
    env = JSON.parse(host.env() || "{}");
  } catch (_) {
    env = {};
  }

  globalThis.process = {
    env: env,
    argv: ["pi", ""],
    platform: host.platform(),
    arch: "",
    pid: 0,
    version: "v22.0.0",
    versions: { node: "22.0.0" },
    cwd: function () { return host.cwd(); },
    exitCode: 0,
    exit: function (code) {
      throw __pi_call_error("process.exit(" + (code === undefined ? 0 : code) + ") is not supported inside a Pi extension");
    },
    nextTick: globalThis.process.nextTick,
    hrtime: function () {
      var ms = Date.now();
      return [Math.floor(ms / 1000), (ms % 1000) * 1e6];
    },
    memoryUsage: function () {
      return { rss: 0, heapTotal: 0, heapUsed: 0, external: 0 };
    },
    on: function () { return globalThis.process; },
    once: function () { return globalThis.process; },
    off: function () { return globalThis.process; },
    emit: function () { return false; },
    listeners: function () { return []; },
    stdout: { write: function (text) { host.log("log", String(text).replace(/\n$/, "")); return true; }, isTTY: false },
    stderr: { write: function (text) { host.log("error", String(text).replace(/\n$/, "")); return true; }, isTTY: false },
    stdin: { isTTY: false, on: function () {} },
  };

  // ---------------------------------------------------------------- Buffer
  //
  // A deliberately small subset: the extensions in the upstream corpus use
  // Buffer for base64 and utf8 payloads, not for binary protocols.

  var BASE64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

  function utf8Encode(text) {
    var bytes = [];
    for (var i = 0; i < text.length; i++) {
      var code = text.charCodeAt(i);
      if (code < 0x80) bytes.push(code);
      else if (code < 0x800) {
        bytes.push(0xc0 | (code >> 6), 0x80 | (code & 0x3f));
      } else if (code >= 0xd800 && code <= 0xdbff && i + 1 < text.length) {
        var next = text.charCodeAt(++i);
        var point = 0x10000 + ((code - 0xd800) << 10) + (next - 0xdc00);
        bytes.push(0xf0 | (point >> 18), 0x80 | ((point >> 12) & 0x3f), 0x80 | ((point >> 6) & 0x3f), 0x80 | (point & 0x3f));
      } else {
        bytes.push(0xe0 | (code >> 12), 0x80 | ((code >> 6) & 0x3f), 0x80 | (code & 0x3f));
      }
    }
    return bytes;
  }

  function utf8Decode(bytes) {
    var out = "";
    for (var i = 0; i < bytes.length;) {
      var byte = bytes[i++];
      if (byte < 0x80) out += String.fromCharCode(byte);
      else if (byte < 0xe0) out += String.fromCharCode(((byte & 0x1f) << 6) | (bytes[i++] & 0x3f));
      else if (byte < 0xf0) out += String.fromCharCode(((byte & 0x0f) << 12) | ((bytes[i++] & 0x3f) << 6) | (bytes[i++] & 0x3f));
      else {
        var point = ((byte & 0x07) << 18) | ((bytes[i++] & 0x3f) << 12) | ((bytes[i++] & 0x3f) << 6) | (bytes[i++] & 0x3f);
        point -= 0x10000;
        out += String.fromCharCode(0xd800 + (point >> 10), 0xdc00 + (point & 0x3ff));
      }
    }
    return out;
  }

  function base64Encode(bytes) {
    var out = "";
    for (var i = 0; i < bytes.length; i += 3) {
      var b0 = bytes[i], b1 = bytes[i + 1], b2 = bytes[i + 2];
      out += BASE64[b0 >> 2];
      out += BASE64[((b0 & 3) << 4) | ((b1 === undefined ? 0 : b1) >> 4)];
      out += b1 === undefined ? "=" : BASE64[((b1 & 15) << 2) | ((b2 === undefined ? 0 : b2) >> 6)];
      out += b2 === undefined ? "=" : BASE64[b2 & 63];
    }
    return out;
  }

  function base64Decode(text) {
    var clean = String(text).replace(/[^A-Za-z0-9+/]/g, "");
    var bytes = [];
    for (var i = 0; i < clean.length; i += 4) {
      var c0 = BASE64.indexOf(clean[i]);
      var c1 = BASE64.indexOf(clean[i + 1]);
      var c2 = clean[i + 2] === undefined ? -1 : BASE64.indexOf(clean[i + 2]);
      var c3 = clean[i + 3] === undefined ? -1 : BASE64.indexOf(clean[i + 3]);
      bytes.push((c0 << 2) | (c1 >> 4));
      if (c2 >= 0) bytes.push(((c1 & 15) << 4) | (c2 >> 2));
      if (c3 >= 0) bytes.push(((c2 & 3) << 6) | c3);
    }
    return bytes;
  }

  function BufferView(bytes) {
    this.bytes = bytes;
    this.length = bytes.length;
  }

  BufferView.prototype.toString = function (encoding) {
    var format = (encoding || "utf8").toLowerCase();
    if (format === "base64") return base64Encode(this.bytes);
    if (format === "hex") {
      return this.bytes.map(function (byte) { return (byte < 16 ? "0" : "") + byte.toString(16); }).join("");
    }
    return utf8Decode(this.bytes);
  };

  BufferView.prototype.slice = function (start, end) {
    return new BufferView(this.bytes.slice(start, end));
  };

  BufferView.prototype.subarray = BufferView.prototype.slice;

  globalThis.Buffer = {
    from: function (value, encoding) {
      if (value instanceof BufferView) return new BufferView(value.bytes.slice());
      if (Array.isArray(value)) return new BufferView(value.slice());
      var text = String(value);
      var format = (encoding || "utf8").toLowerCase();
      if (format === "base64") return new BufferView(base64Decode(text));
      if (format === "hex") {
        var bytes = [];
        for (var i = 0; i < text.length; i += 2) bytes.push(parseInt(text.substr(i, 2), 16));
        return new BufferView(bytes);
      }
      return new BufferView(utf8Encode(text));
    },
    alloc: function (size) {
      var bytes = [];
      for (var i = 0; i < size; i++) bytes.push(0);
      return new BufferView(bytes);
    },
    isBuffer: function (value) {
      return value instanceof BufferView;
    },
    concat: function (list) {
      var bytes = [];
      for (var i = 0; i < list.length; i++) bytes = bytes.concat(list[i].bytes);
      return new BufferView(bytes);
    },
    byteLength: function (value, encoding) {
      return globalThis.Buffer.from(value, encoding).length;
    },
  };

  globalThis.__pi_buffer_view = BufferView;

  // ---------------------------------------------------------------- text codecs

  globalThis.TextEncoder = function TextEncoder() {};
  globalThis.TextEncoder.prototype.encode = function (text) {
    var bytes = utf8Encode(String(text));
    return { buffer: bytes, length: bytes.length, toString: function () { return utf8Decode(bytes); } };
  };

  globalThis.TextDecoder = function TextDecoder() {};
  globalThis.TextDecoder.prototype.decode = function (bytes) {
    if (bytes === undefined || bytes === null) return "";
    return utf8Decode(bytes.buffer || bytes);
  };

  // ---------------------------------------------------------------- url
  //
  // WHATWG-style URL subset: special schemes (http/https/ws/wss/ftp/file) and
  // non-special schemes, authority/userinfo/port/default-port handling, opaque
  // paths, relative resolution (dot segments, query-only, hash-only, empty ref,
  // `//authority` and `/path` references), `file:` drive letters and `localhost`
  // folding. IDNA punycode and full IPv4/IPv6 canonicalization are not modelled.
  // Pure JS so instances and thrown TypeErrors are native to Jint in both JIT and
  // Native AOT (no reflective CLR bridging).

  function encodePiece(text) {
    try {
      return encodeURIComponent(text);
    } catch (_) {
      return encodeURIComponent(String(text).replace(/[\uD800-\uDFFF]/g, "\uFFFD"));
    }
  }

  // Percent-encode per WHATWG encode sets: `%` itself is never encoded, so
  // existing `%XX` escapes survive without being double-encoded.
  function percentEncode(text, extraSet, c0Only) {
    var out = "";
    for (var i = 0; i < text.length; i++) {
      var code = text.charCodeAt(i);
      var ch = text.charAt(i);
      if (c0Only) {
        if (code > 0x1F && code <= 0x7E) { out += ch; continue; }
      } else if (code > 0x20 && code < 0x7F && extraSet.indexOf(ch) < 0) {
        out += ch;
        continue;
      }
      if (code >= 0xD800 && code <= 0xDBFF && i + 1 < text.length) {
        var low = text.charCodeAt(i + 1);
        if (low >= 0xDC00 && low <= 0xDFFF) { ch += text.charAt(++i); }
      }
      out += encodePiece(ch);
    }
    return out;
  }

  function decodeLenient(text) {
    try {
      return decodeURIComponent(text);
    } catch (_) {
      return text;
    }
  }

  function cleanUrlText(text) {
    return String(text)
      .replace(/^[\x00-\x20]+/, "")
      .replace(/[\x00-\x20]+$/, "")
      .replace(/[\t\n\r]/g, "");
  }

  var DEFAULT_PORTS = { "ftp:": "21", "http:": "80", "https:": "443", "ws:": "80", "wss:": "443" };

  function isSpecialProtocol(protocol) {
    return protocol === "file:" || Object.prototype.hasOwnProperty.call(DEFAULT_PORTS, protocol);
  }

  function isDriveLetter(text) {
    return text.length === 2 && /^[A-Za-z][:|]$/.test(text);
  }

  function isSingleDot(text) {
    return text === "." || /^%2e$/i.test(text);
  }

  function isDoubleDot(text) {
    return text === ".." || /^(?:\.%2e|%2e\.|%2e%2e)$/i.test(text);
  }

  function invalidUrl(text) {
    throw new TypeError("Invalid URL: " + text);
  }

  // Fold `/`-separated path with WHATWG `.` / `..` (and `%2e` spellings) rules.
  function foldUrlPath(rawPath, leadingSlash, isFile) {
    if (rawPath === "" && !isFile) return leadingSlash ? "/" : "";
    var parts = rawPath.split("/");
    var start = rawPath.charAt(0) === "/" ? 1 : 0;
    var segments = [];
    for (var i = start; i < parts.length; i++) {
      var segment = parts[i];
      var atEnd = i === parts.length - 1;
      if (isDoubleDot(segment)) {
        if (segments.length > 0 && !(isFile && segments.length === 1 && isDriveLetter(segments[0]))) {
          segments.pop();
        }
        if (atEnd) segments.push("");
      } else if (isSingleDot(segment)) {
        if (atEnd) segments.push("");
      } else {
        if (isFile && segments.length === 0 && isDriveLetter(segment)) {
          segment = segment.charAt(0) + ":";
        }
        segments.push(segment);
      }
    }
    var body = segments.map(function (s) { return percentEncode(s, " \"#<>?`{}", false); }).join("/");
    if (leadingSlash || isFile) return "/" + body;
    return body;
  }

  // Split query / fragment off a path tail. `query` and `hash` are stored without
  // their leading `?` / `#`, and `null` means absent (so `?` vs no `?` round-trips).
  function splitQueryHash(tail, special) {
    var hash = null;
    var query = null;
    var hashIndex = tail.indexOf("#");
    var beforeHash = tail;
    if (hashIndex >= 0) {
      hash = percentEncode(tail.slice(hashIndex + 1), " \"<>`", false);
      beforeHash = tail.slice(0, hashIndex);
    }
    var queryIndex = beforeHash.indexOf("?");
    if (queryIndex >= 0) {
      query = percentEncode(beforeHash.slice(queryIndex + 1), special ? " \"#<>'" : " \"#<>", false);
      beforeHash = beforeHash.slice(0, queryIndex);
    }
    return { path: beforeHash, query: query, hash: hash };
  }

  function parseAuthority(authorityText, protocol, special, isFile) {
    var username = "";
    var password = "";
    var hostport = authorityText;
    var at = authorityText.lastIndexOf("@");
    if (at >= 0) {
      if (isFile) invalidUrl(authorityText);
      var userinfo = authorityText.slice(0, at);
      hostport = authorityText.slice(at + 1);
      var colonInUser = userinfo.indexOf(":");
      if (colonInUser < 0) {
        username = percentEncode(userinfo, " \"#<>?`{}/;=@[\\]^|", false);
      } else {
        username = percentEncode(userinfo.slice(0, colonInUser), " \"#<>?`{}/;=@[\\]^|", false);
        password = percentEncode(userinfo.slice(colonInUser + 1), " \"#<>?`{}/;=@[\\]^|", false);
      }
    }

    var hostname = "";
    var portText = "";
    if (hostport.charAt(0) === "[") {
      var close = hostport.indexOf("]");
      if (close < 0) invalidUrl(authorityText);
      var inner = hostport.slice(1, close);
      if (!/^[0-9A-Fa-f:.]+$/.test(inner) || inner.indexOf(":") < 0) invalidUrl(authorityText);
      var after = hostport.slice(close + 1);
      if (after !== "" && after.charAt(0) !== ":") invalidUrl(authorityText);
      hostname = "[" + inner.toLowerCase() + "]";
      portText = after === "" ? "" : after.slice(1);
      if (isFile && portText !== "") invalidUrl(authorityText);
    } else {
      var colon = hostport.lastIndexOf(":");
      if (colon >= 0) {
        if (isFile) invalidUrl(authorityText);
        portText = hostport.slice(colon + 1);
        hostport = hostport.slice(0, colon);
      }
      hostname = special ? decodeLenient(hostport).toLowerCase() : hostport;
      var forbidden = special ? /[\x00-\x20\x7F#%/:<>?@[\]\\^|]/ : /[\x00-\x20#/:<>?@[\]\\^|]/;
      if (forbidden.test(hostname)) invalidUrl(authorityText);
      if (isFile && hostname === "localhost") hostname = "";
    }

    if (special && !isFile && hostname.length === 0) invalidUrl(authorityText);

    var port = "";
    if (portText !== "") {
      if (!/^\d+$/.test(portText)) invalidUrl(authorityText);
      var numeric = Number(portText);
      if (numeric > 65535) invalidUrl(authorityText);
      var normalized = String(numeric);
      port = DEFAULT_PORTS[protocol] === normalized ? "" : normalized;
    }

    return { username: username, password: password, hostname: hostname, port: port };
  }

  function makeAuthorityState(protocol, special, isFile, hasAuthority, authText, tail, emptyPathAsSlash) {
    var authority = authText !== null
      ? parseAuthority(authText, protocol, special, isFile)
      : { username: "", password: "", hostname: "", port: "" };
    var parts = splitQueryHash(tail, special);
    var pathname = foldUrlPath(parts.path, hasAuthority && (special || parts.path !== ""), isFile);
    if (hasAuthority && special && !isFile && pathname === "") pathname = "/";
    if (isFile && pathname === "") pathname = "/";
    return {
      protocol: protocol,
      special: special,
      isFile: isFile,
      hasAuthority: hasAuthority,
      username: authority.username,
      password: authority.password,
      hostname: authority.hostname,
      port: authority.port,
      pathname: pathname,
      query: parts.query,
      hash: parts.hash,
    };
  }

  function parseAbsoluteUrl(cleaned) {
    var match = /^([A-Za-z][A-Za-z0-9+.-]*):/.exec(cleaned);
    if (!match) invalidUrl(cleaned);
    var protocol = match[1].toLowerCase() + ":";
    var special = isSpecialProtocol(protocol);
    var isFile = protocol === "file:";
    var rest = cleaned.slice(match[0].length);

    if (isFile) {
      rest = rest.replace(/\\/g, "/");
      if (rest.slice(0, 2) === "//") {
        var afterTwo = rest.slice(2);
        var end = afterTwo.search(/[/?#]/);
        var authCandidate = end < 0 ? afterTwo : afterTwo.slice(0, end);
        var tail = end < 0 ? "" : afterTwo.slice(end);
        if (isDriveLetter(authCandidate)) {
          // `file://C:/x`: drive letter belongs to the path, not the authority.
          return makeAuthorityState(protocol, true, true, true, "", "/" + afterTwo, true);
        }
        var fileTail = tail === "" || tail.charAt(0) === "/" ? tail : "/" + tail;
        return makeAuthorityState(protocol, true, true, true, authCandidate, fileTail, true);
      }
      // Single leading slash (`file:/x`) or bare path (`file:x`): no authority host.
      var pathSource = rest.charAt(0) === "/" ? rest : "/" + rest;
      return makeAuthorityState(protocol, true, true, true, "", pathSource, true);
    }

    if (special) {
      rest = rest.replace(/\\/g, "/").replace(/^\/+/, "");
      var specialEnd = rest.search(/[/?#]/);
      var specialAuth = specialEnd < 0 ? rest : rest.slice(0, specialEnd);
      var specialTail = specialEnd < 0 ? "" : rest.slice(specialEnd);
      return makeAuthorityState(protocol, true, false, true, specialAuth, specialTail, true);
    }

    if (rest.slice(0, 2) === "//") {
      var afterSlashes = rest.slice(2);
      var nonSpecialEnd = afterSlashes.search(/[/?#]/);
      var nonSpecialAuth = nonSpecialEnd < 0 ? afterSlashes : afterSlashes.slice(0, nonSpecialEnd);
      var nonSpecialTail = nonSpecialEnd < 0 ? "" : afterSlashes.slice(nonSpecialEnd);
      return makeAuthorityState(protocol, false, false, true, nonSpecialAuth, nonSpecialTail, false);
    }

    // Opaque path (`mailto:...`, `data:...`): no authority, opaque pathname.
    var opaqueParts = splitQueryHash(rest, false);
    var trailing = opaqueParts.query === null && opaqueParts.hash === null ? opaqueParts.path.replace(/ +$/, "") : opaqueParts.path;
    return {
      protocol: protocol,
      special: false,
      isFile: false,
      hasAuthority: false,
      username: "",
      password: "",
      hostname: "",
      port: "",
      pathname: percentEncode(trailing, "", true),
      query: opaqueParts.query,
      hash: opaqueParts.hash,
    };
  }

  function baseAuthorityPrefix(base) {
    var prefix = base.protocol + "//";
    if (base.username || base.password) {
      prefix += base.username + (base.password ? ":" + base.password : "") + "@";
    }
    return prefix + base.hostname + (base.port ? ":" + base.port : "");
  }

  function resolveAgainstBase(input, base) {
    if (!base.hasAuthority && !base.special) {
      // Only fragment-only references resolve against opaque bases.
      if (input.charAt(0) !== "#") invalidUrl(input);
      var opaqueCopy = copyState(base);
      opaqueCopy.hash = percentEncode(input.slice(1), " \"<>`", false);
      return opaqueCopy;
    }

    if (base.special) input = input.replace(/\\/g, "/");

    if (input === "") {
      var sameDoc = copyState(base);
      sameDoc.hash = null;
      return sameDoc;
    }
    if (input.charAt(0) === "#") {
      var fragCopy = copyState(base);
      fragCopy.hash = percentEncode(input.slice(1), " \"<>`", false);
      return fragCopy;
    }
    if (input.charAt(0) === "?") {
      var queryCopy = copyState(base);
      var qParts = splitQueryHash(input, base.special);
      queryCopy.query = qParts.query;
      queryCopy.hash = qParts.hash;
      return queryCopy;
    }
    if (input.slice(0, 2) === "//") {
      return parseAbsoluteUrl(base.protocol + input);
    }

    var pathAndMore;
    var rootRelative = input.charAt(0) === "/";
    if (base.isFile && !rootRelative && isDriveLetter(input.slice(0, 2))
        && (input.length === 2 || input.charAt(2) === "/")) {
      rootRelative = true;
      input = "/" + input.charAt(0) + ":" + input.slice(2);
    }

    if (rootRelative) {
      pathAndMore = input;
    } else {
      var dir = base.pathname.slice(0, base.pathname.lastIndexOf("/") + 1);
      pathAndMore = dir + input;
    }

    var parts = splitQueryHash(pathAndMore, base.special);
    var pathname = foldUrlPath(parts.path, base.hasAuthority, base.isFile);
    if (base.hasAuthority && base.special && pathname === "") pathname = "/";

    return {
      protocol: base.protocol,
      special: base.special,
      isFile: base.isFile,
      hasAuthority: base.hasAuthority,
      username: base.username,
      password: base.password,
      hostname: base.hostname,
      port: base.port,
      pathname: pathname,
      query: parts.query,
      hash: parts.hash,
    };
  }

  function copyState(state) {
    return {
      protocol: state.protocol,
      special: state.special,
      isFile: state.isFile,
      hasAuthority: state.hasAuthority,
      username: state.username,
      password: state.password,
      hostname: state.hostname,
      port: state.port,
      pathname: state.pathname,
      query: state.query,
      hash: state.hash,
    };
  }

  function parseUrlState(value, base) {
    var input = cleanUrlText(value);
    var baseState = base === null ? null : parseAbsoluteUrl(cleanUrlText(base));
    if (baseState === null) return parseAbsoluteUrl(input);

    // A special scheme equal to the base's scheme is a relative reference in WHATWG
    // (`new URL("file:foo", "file:///a/b.js")` -> `file:///a/foo`, same for `https:foo`).
    var schemeMatch = /^([A-Za-z][A-Za-z0-9+.-]*):/.exec(input);
    if (schemeMatch) {
      var schemeProtocol = schemeMatch[1].toLowerCase() + ":";
      if (baseState.special && schemeProtocol === baseState.protocol) {
        return resolveAgainstBase(input.slice(schemeMatch[0].length), baseState);
      }
      return parseAbsoluteUrl(input);
    }

    return resolveAgainstBase(input, baseState);
  }

  function serializeUrl(self) {
    var out = self._protocol;
    if (self._hasAuthority) {
      out += "//";
      if (self._username || self._password) {
        out += self._username + (self._password ? ":" + self._password : "") + "@";
      }
      out += self._hostname + (self._port ? ":" + self._port : "");
    }
    out += self._pathname;
    if (self._query !== null) out += "?" + self._query;
    if (self._hash !== null) out += "#" + self._hash;
    return out;
  }

  function decodeFormPart(text) {
    return decodeLenient(text.replace(/\+/g, " "));
  }

  function encodeFormPart(text) {
    return encodePiece(text)
      .replace(/%20/g, "+")
      .replace(/[!~'()]/g, function (ch) {
        return "%" + ch.charCodeAt(0).toString(16).toUpperCase();
      });
  }

  function URLSearchParamsShim(init, onChange) {
    this._onChange = typeof onChange === "function" ? onChange : null;
    this.pairs = [];
    if (typeof init === "string") {
      this._parse(init);
    } else if (Array.isArray(init)) {
      for (var i = 0; i < init.length; i++) {
        this.pairs.push([String(init[i][0]), String(init[i][1])]);
      }
    } else if (init && typeof init === "object") {
      var keys = Object.keys(init);
      for (var k = 0; k < keys.length; k++) {
        this.pairs.push([String(keys[k]), String(init[keys[k]])]);
      }
    }
  }
  URLSearchParamsShim.prototype._parse = function (text) {
    var clean = String(text).replace(/^\?/, "");
    this.pairs = [];
    if (clean === "") return;
    clean.split("&").forEach(function (part) {
      if (part === "") return;
      var index = part.indexOf("=");
      var key = index < 0 ? part : part.slice(0, index);
      var value = index < 0 ? "" : part.slice(index + 1);
      this.pairs.push([decodeFormPart(key), decodeFormPart(value)]);
    }, this);
  };
  URLSearchParamsShim.prototype._notify = function () {
    if (this._onChange) this._onChange();
  };
  URLSearchParamsShim.prototype.get = function (name) {
    var key = String(name);
    for (var i = 0; i < this.pairs.length; i++) if (this.pairs[i][0] === key) return this.pairs[i][1];
    return null;
  };
  URLSearchParamsShim.prototype.getAll = function (name) {
    var key = String(name);
    return this.pairs.filter(function (pair) { return pair[0] === key; }).map(function (pair) { return pair[1]; });
  };
  URLSearchParamsShim.prototype.has = function (name) { return this.get(name) !== null; };
  URLSearchParamsShim.prototype.append = function (name, value) {
    this.pairs.push([String(name), String(value)]);
    this._notify();
  };
  URLSearchParamsShim.prototype.set = function (name, value) {
    var key = String(name);
    var val = String(value);
    var found = false;
    var next = [];
    for (var i = 0; i < this.pairs.length; i++) {
      if (this.pairs[i][0] === key) {
        if (!found) { next.push([key, val]); found = true; }
      } else {
        next.push(this.pairs[i]);
      }
    }
    if (!found) next.push([key, val]);
    this.pairs = next;
    this._notify();
  };
  URLSearchParamsShim.prototype.delete = function (name) {
    var key = String(name);
    this.pairs = this.pairs.filter(function (pair) { return pair[0] !== key; });
    this._notify();
  };
  URLSearchParamsShim.prototype.remove = URLSearchParamsShim.prototype.delete;
  URLSearchParamsShim.prototype.toString = function () {
    return this.pairs.map(function (pair) {
      return encodeFormPart(pair[0]) + "=" + encodeFormPart(pair[1]);
    }).join("&");
  };
  URLSearchParamsShim.prototype.forEach = function (fn, thisArg) {
    this.pairs.forEach(function (pair) { fn.call(thisArg, pair[1], pair[0], this); }, this);
  };

  globalThis.URLSearchParams = URLSearchParamsShim;

  function URLShim(value, base) {
    var state = base === undefined
      ? parseUrlState(String(value), null)
      : parseUrlState(String(value), String(base));
    this._applyState(state);
  }

  URLShim.prototype._applyState = function (state) {
    this._protocol = state.protocol;
    this._special = state.special;
    this._isFile = state.isFile;
    this._hasAuthority = state.hasAuthority;
    this._username = state.username;
    this._password = state.password;
    this._hostname = state.hostname;
    this._port = state.port;
    this._pathname = state.pathname;
    this._query = state.query;
    this._hash = state.hash;
    var self = this;
    if (!this._searchParams) {
      this._searchParams = new URLSearchParamsShim(state.query || "", function () {
        self._query = self._searchParams.pairs.length > 0 ? self._searchParams.toString() : null;
      });
    } else {
      this._searchParams._parse(state.query || "");
    }
  };

  function defineUrlProperty(name, get, set) {
    Object.defineProperty(URLShim.prototype, name, { get: get, set: set, enumerable: true, configurable: true });
  }

  defineUrlProperty("href", function () { return serializeUrl(this); }, function (value) {
    this._applyState(parseUrlState(String(value), null));
  });
  defineUrlProperty("origin", function () {
    if (this._special && !this._isFile) return this._protocol + "//" + this._hostname + (this._port ? ":" + this._port : "");
    return "null";
  }, undefined);
  defineUrlProperty("protocol", function () { return this._protocol; }, function (value) {
    var next = String(value).replace(/:$/, "").toLowerCase();
    if (!/^[a-z][a-z0-9+.-]*$/.test(next)) return;
    var nextProtocol = next + ":";
    var nextSpecial = isSpecialProtocol(nextProtocol);
    if (nextSpecial !== this._special) return;
    this._protocol = nextProtocol;
    this._isFile = nextProtocol === "file:";
    var defaultPort = DEFAULT_PORTS[nextProtocol];
    if (defaultPort && this._port === defaultPort) this._port = "";
  });
  defineUrlProperty("host", function () {
    return this._hostname + (this._port ? ":" + this._port : "");
  }, function (value) {
    if (!this._hasAuthority || this._isFile) return;
    var text = String(value);
    var match = /^([^:]*)(?::(\d*))?$/.exec(text);
    if (!match) return;
    var host = this._special ? match[1].toLowerCase() : match[1];
    if (!host || /[\x00-\x20#/:<>?@[\]\\^|]/.test(host)) return;
    this._hostname = host;
    this._port = match[2] !== undefined ? match[2] : "";
    if (DEFAULT_PORTS[this._protocol] === this._port) this._port = "";
  });
  defineUrlProperty("hostname", function () { return this._hostname; }, function (value) {
    if (!this._hasAuthority || this._isFile) return;
    var host = String(value);
    if (host === "" || /[\x00-\x20#/:<>?@[\]\\^|]/.test(host)) return;
    this._hostname = this._special ? host.toLowerCase() : host;
  });
  defineUrlProperty("port", function () { return this._port; }, function (value) {
    if (!this._hasAuthority || this._isFile) return;
    var port = String(value);
    if (port === "") { this._port = ""; return; }
    if (!/^\d+$/.test(port) || Number(port) > 65535) return;
    var normalized = String(Number(port));
    this._port = DEFAULT_PORTS[this._protocol] === normalized ? "" : normalized;
  });
  defineUrlProperty("pathname", function () { return this._pathname; }, function (value) {
    if (!this._hasAuthority && this._special) return;
    var path = String(value).replace(/^\/+/, "");
    this._pathname = foldUrlPath((this._hasAuthority || this._isFile ? "/" : "") + path, this._hasAuthority, this._isFile);
    if (this._isFile && this._pathname === "") this._pathname = "/";
  });
  defineUrlProperty("search", function () { return this._query ? "?" + this._query : ""; }, function (value) {
    var text = String(value);
    if (text === "" || text === "?") {
      this._query = text === "?" ? "" : null;
    } else {
      this._query = percentEncode(text.replace(/^\?/, ""), this._special ? " \"#<>'" : " \"#<>", false);
    }
    this._searchParams._parse(this._query || "");
  });
  defineUrlProperty("hash", function () { return this._hash ? "#" + this._hash : ""; }, function (value) {
    var text = String(value);
    this._hash = text === "" || text === "#" ? (text === "#" ? "" : null) : percentEncode(text.replace(/^#/, ""), " \"<>`", false);
  });
  defineUrlProperty("searchParams", function () { return this._searchParams; }, undefined);
  defineUrlProperty("username", function () { return this._username; }, function (value) {
    if (!this._hasAuthority || this._isFile) return;
    this._username = percentEncode(String(value), " \"#<>?`{}/;=@[\\]^|", false);
  });
  defineUrlProperty("password", function () { return this._password; }, function (value) {
    if (!this._hasAuthority || this._isFile) return;
    this._password = percentEncode(String(value), " \"#<>?`{}/;=@[\\]^|", false);
  });

  URLShim.prototype.toString = function () { return serializeUrl(this); };
  URLShim.prototype.toJSON = function () { return serializeUrl(this); };

  URLShim.canParse = function (value, base) {
    try {
      new URLShim(value, base);
      return true;
    } catch (_) {
      return false;
    }
  };
  URLShim.parse = function (value, base) {
    try {
      return base === undefined ? new URLShim(value) : new URLShim(value, base);
    } catch (_) {
      return null;
    }
  };

  globalThis.URL = URLShim;

  // ---------------------------------------------------------------- api facade

  function register(callback) {
    return globalThis.__pi_register_callback(callback);
  }

  // TypeBox schemas carry optionality out of band (`Type.Optional`). The host
  // wants plain JSON Schema, so optionality turns into `required` entries here.
  globalThis.__pi_normalize_schema = function normalize(schema) {
    if (schema === null || schema === undefined || typeof schema !== "object") return schema;
    if (Array.isArray(schema)) return schema.map(normalize);

    var out = {};
    var keys = Object.keys(schema);
    for (var i = 0; i < keys.length; i++) {
      var key = keys[i];
      if (key === "__piOptional" || key === "__pi_optional") continue;
      out[key] = normalize(schema[key]);
    }

    if (schema.properties && typeof schema.properties === "object") {
      var required = [];
      var names = Object.keys(schema.properties);
      for (var j = 0; j < names.length; j++) {
        var property = schema.properties[names[j]];
        var isOptional = property && typeof property === "object"
          && (property.__piOptional === true || property.__pi_optional === true);
        if (!isOptional) required.push(names[j]);
      }
      if (required.length > 0) out.required = required;
      else delete out.required;
    }

    return out;
  };

  function makeSignal() {
    return {
      aborted: false,
      reason: undefined,
      addEventListener: function () {},
      removeEventListener: function () {},
      throwIfAborted: function () {},
    };
  }

  /**
   * Upstream themes colorize text with `theme.fg(name, text)` and style it with
   * `theme.bold(text)`. The host does not ship the theme table to JavaScript yet,
   * so the facade keeps every function callable and returns the text unchanged.
   */
  function makeTheme(name) {
    var pass = function (text) { return text === undefined || text === null ? "" : String(text); };
    return {
      name: typeof name === "string" ? name : "default",
      fg: function (_color, text) { return pass(text); },
      bg: function (_color, text) { return pass(text); },
      color: function (_color, text) { return pass(text); },
      bold: pass,
      dim: pass,
      italic: pass,
      underline: pass,
      inverse: pass,
      accent: pass,
      muted: pass,
      error: pass,
      warning: pass,
      success: pass,
      info: pass,
      border: pass,
      toolTitle: pass,
      toolOutput: pass,
      reset: pass,
    };
  }

  /**
   * `ctx.sessionManager`. The id and file come with the context payload; the entry
   * list is fetched on demand, because a session can hold thousands of entries and
   * most handlers never read them.
   */
  function makeSessionManager(handle, snapshot) {
    var data = snapshot || {};
    return {
      sessionId: data.sessionId,
      sessionFile: data.sessionFile,
      getSessionId: function () { return data.sessionId; },
      getSessionFile: function () { return data.sessionFile; },
      getBranch: function () { return __pi_call("ctx.session.entries", { handle: handle }) || []; },
      getEntries: function () { return __pi_call("ctx.session.entries", { handle: handle }) || []; },
      getCwd: function () { return data.cwd; },
    };
  }

  function makeUi(handle, snapshot) {
    var ui = {};
    var data = snapshot || {};

    ui.notify = function (message, level) {
      __pi_call("ui.notify", { handle: handle, message: String(message), level: level || "info" });
    };

    ui.setStatus = function (key, text) {
      __pi_call("ui.setStatus", { handle: handle, key: String(key), text: text === undefined ? undefined : String(text) });
    };

    ui.setWidget = function (key, lines) {
      __pi_call("ui.setWidget", { handle: handle, key: String(key), lines: lines });
    };

    ui.setTitle = function (title) {
      __pi_call("ui.setTitle", { handle: handle, title: String(title) });
    };

    ui.setEditorText = function (text) {
      __pi_call("ui.setEditorText", { handle: handle, text: String(text) });
    };

    ui.getEditorText = function () {
      return __pi_call("ui.getEditorText", { handle: handle }) || "";
    };

    ui.pasteToEditor = function (text) {
      __pi_call("ui.setEditorText", { handle: handle, text: String(text) });
    };

    ui.select = function (title, options, opts) {
      return Promise.resolve(__pi_call("ui.select", { handle: handle, title: title, options: options, opts: opts }));
    };

    ui.confirm = function (title, message, opts) {
      return Promise.resolve(__pi_call("ui.confirm", { handle: handle, title: title, message: message, opts: opts }));
    };

    ui.input = function (title, placeholder, opts) {
      return Promise.resolve(__pi_call("ui.input", { handle: handle, title: title, placeholder: placeholder, opts: opts }));
    };

    ui.editor = function (title, prefill) {
      return Promise.resolve(__pi_call("ui.editor", { handle: handle, title: title, prefill: prefill }));
    };

    ui.custom = function (factory, options) {
      // The component protocol needs the TUI render loop; the host reports whether
      // it is available instead of silently returning an empty component.
      var result = __pi_call("ui.custom", { handle: handle, hasFactory: typeof factory === "function" });
      if (result && result.unsupported) throw __pi_call_error(result.unsupported);
      if (options && options.overlay) return undefined;
      return undefined;
    };

    ui.setFooter = function () { __pi_call("ui.unsupported", { handle: handle, method: "setFooter" }); };
    ui.setHeader = function () { __pi_call("ui.unsupported", { handle: handle, method: "setHeader" }); };
    ui.setEditorComponent = function () { __pi_call("ui.unsupported", { handle: handle, method: "setEditorComponent" }); };
    ui.addAutocompleteProvider = function () { __pi_call("ui.unsupported", { handle: handle, method: "addAutocompleteProvider" }); };
    ui.setWorkingMessage = function () {};
    ui.setWorkingVisible = function () {};
    ui.setWorkingIndicator = function () {};
    ui.setHiddenThinkingLabel = function () {};
    ui.setToolsExpanded = function () {};
    ui.getToolsExpanded = function () { return false; };
    ui.requestRender = function () {};
    ui.theme = makeTheme(data.theme);
    ui.getAllThemes = function () { return [ui.theme]; };
    ui.getTheme = function () { return ui.theme; };
    ui.setTheme = function () { return { success: false, error: "Theme switching is not supported" }; };
    ui.showOverlay = function () {};
    ui.setEditorText = ui.setEditorText;

    return ui;
  }

  /**
   * Built-in tool definition (`createReadToolDefinition(cwd)`, `createBashTool(cwd)`, …).
   *
   * Upstream hands extensions the host's own tool definitions so they can wrap the
   * rendering. The real schema is not available to JavaScript here, so the definition
   * carries a permissive object schema and delegates execution to the host's tool
   * runner through the extension context.
   */
  function __piBuiltinTool(name, label, description) {
    return {
      name: name,
      label: label,
      description: description,
      parameters: { type: "object", properties: {}, additionalProperties: true },
      async execute(_toolCallId, params, _signal, _onUpdate, ctx) {
        var result = __pi_call("tool.executeBuiltin", {
          name: name,
          params: params === undefined ? {} : params,
          handle: ctx && ctx.__handle,
        });
        return result === null || result === undefined ? { content: [] } : result;
      },
    };
  }

  globalThis.__pi_builtin_tool = __piBuiltinTool;

  globalThis.__pi_make_context = function (payload) {
    if (!payload) return undefined;
    var handle = payload.handle;

    // Fields that route through the runtime action table are getters: reading them
    // eagerly would either throw (runtime not bound yet) or pay for a value the
    // handler never looks at.
    function lazyField(method) {
      var cached;
      var loaded = false;
      return {
        get: function () {
          if (!loaded) {
            loaded = true;
            cached = __pi_call(method, { handle: handle });
          }
          return cached === null ? undefined : cached;
        },
        configurable: true,
      };
    }

    var ctx = {
      // Host-side identity for capabilities that must call back in later (a tool
      // definition running the built-in tool it wraps).
      __handle: handle,
      cwd: payload.cwd,
      mode: payload.mode,
      hasUI: payload.hasUI,
      modelRegistry: payload.modelRegistry,
      scopedModels: payload.scopedModels,
      signal: makeSignal(),
      sessionManager: makeSessionManager(handle, payload.sessionManager),
      ui: makeUi(handle, payload.ui),
    };

    Object.defineProperty(ctx, "model", lazyField("ctx.model"));
    Object.defineProperty(ctx, "thinkingLevel", lazyField("ctx.thinkingLevel"));
    Object.defineProperty(ctx, "isIdle", lazyField("ctx.isIdle"));

    ctx.shutdown = function () { return Promise.resolve(__pi_call("ctx.shutdown", { handle: handle })); };
    ctx.reload = function () { return Promise.resolve(__pi_call("ctx.reload", { handle: handle })); };
    ctx.compact = function (options) { return Promise.resolve(__pi_call("ctx.compact", { handle: handle, options: options })); };
    ctx.getSystemPrompt = function () { return __pi_call("ctx.getSystemPrompt", { handle: handle }); };
    ctx.getContextUsage = function () { return __pi_call("ctx.getContextUsage", { handle: handle }); };
    ctx.newSession = function (options) { return Promise.resolve(__pi_call("ctx.newSession", { handle: handle, options: options })); };
    ctx.fork = function (entryId, options) { return Promise.resolve(__pi_call("ctx.fork", { handle: handle, entryId: entryId, options: options })); };
    ctx.switchSession = function (sessionPath, options) { return Promise.resolve(__pi_call("ctx.switchSession", { handle: handle, sessionPath: sessionPath, options: options })); };
    ctx.navigateTree = function (targetId, options) { return Promise.resolve(__pi_call("ctx.navigateTree", { handle: handle, targetId: targetId, options: options })); };
    ctx.isProjectTrusted = function () { return __pi_call("ctx.isProjectTrusted", { handle: handle }) === true; };
    return ctx;
  };

  globalThis.__pi_make_api = function () {
    var api = {};

    api.registerTool = function (tool) {
      var payload = {
        name: tool.name,
        label: tool.label,
        description: tool.description,
        parameters: globalThis.__pi_normalize_schema(tool.parameters),
        promptSnippet: tool.promptSnippet,
        promptGuidelines: tool.promptGuidelines,
        renderShell: tool.renderShell,
        exposure: tool.exposure,
        defaultActive: tool.defaultActive,
        annotations: tool.annotations,
        namespace: tool.namespace,
      };

      if (typeof tool.renderCall === "function" || typeof tool.renderResult === "function") {
        __pi_call("host.warn", {
          message: "Tool '" + tool.name + "' declares renderCall/renderResult; the .NET JavaScript "
            + "extension host ignores custom tool rendering and uses the default.",
        });
      }

      if (typeof tool.execute === "function") {
        payload.execute = register(function (toolCallId, params, ctxPayload, updateToken) {
          return tool.execute(
            toolCallId,
            params,
            makeSignal(),
            function (partial) {
              __pi_call("tool.update", { token: updateToken, partial: partial });
            },
            __pi_make_context(ctxPayload));
        });
      }

      __pi_call("registerTool", payload);
    };

    api.registerCommand = function (name, options) {
      var payload = { name: String(name), description: options && options.description };
      if (options && typeof options.handler === "function") {
        payload.handler = register(function (args, ctxPayload) {
          return options.handler(args, __pi_make_context(ctxPayload));
        });
      }
      if (options && typeof options.getArgumentCompletions === "function") {
        payload.completions = register(function (args) {
          return options.getArgumentCompletions(args);
        });
      }
      __pi_call("registerCommand", payload);
    };

    api.registerShortcut = function (shortcut, options) {
      var payload = { shortcut: String(shortcut), description: options && options.description };
      if (options && typeof options.handler === "function") {
        payload.handler = register(function (ctxPayload) {
          return options.handler(__pi_make_context(ctxPayload));
        });
      }
      __pi_call("registerShortcut", payload);
    };

    api.registerFlag = function (name, options) {
      __pi_call("registerFlag", {
        name: String(name),
        description: options && options.description,
        type: (options && options.type) || "boolean",
        defaultValue: options && options.default,
      });
    };

    api.getFlag = function (name) {
      var value = __pi_call("getFlag", { name: String(name) });
      return value === null ? undefined : value;
    };

    api.on = function (eventName, handler) {
      // The host sends the context as JSON; it has to be rebuilt into the same shape
      // commands and tools receive, or `ctx.ui` / `ctx.sessionManager` are plain data.
      var id = register(function (event, ctxPayload) {
        return handler(event, __pi_make_context(ctxPayload));
      });
      __pi_call("on", { event: String(eventName), handler: id });
      return function () {
        __pi_call("off", { event: String(eventName), handler: id });
        __pi_release_callback(id);
      };
    };

    api.events = {
      on: function (name, handler) {
        var id = register(handler);
        __pi_call("events.subscribe", { name: String(name), handler: id });
        return function () {
          __pi_call("events.unsubscribe", { name: String(name), handler: id });
          __pi_release_callback(id);
        };
      },
      emit: function (name, data) {
        __pi_call("events.emit", { name: String(name), data: data });
      },
    };

    api.exec = function (command, args, options) {
      return Promise.resolve(__pi_call("exec", {
        command: String(command),
        args: args || [],
        options: options || {},
      }));
    };

    api.sendMessage = function (message, options) {
      __pi_call("sendMessage", { message: message, options: options });
    };

    api.sendUserMessage = function (content, options) {
      __pi_call("sendUserMessage", { content: content, options: options });
    };

    api.appendEntry = function (customType, data) {
      __pi_call("appendEntry", { customType: String(customType), data: data });
    };

    api.setSessionName = function (name) {
      __pi_call("setSessionName", { name: String(name) });
    };

    api.getSessionName = function () {
      return __pi_call("getSessionName", {});
    };

    api.setLabel = function (entryId, label) {
      __pi_call("setLabel", { entryId: String(entryId), label: label });
    };

    api.getActiveTools = function () {
      return __pi_call("getActiveTools", {}) || [];
    };

    api.getAllTools = function () {
      return __pi_call("getAllTools", {}) || [];
    };

    api.setActiveTools = function (names) {
      __pi_call("setActiveTools", { names: names || [] });
    };

    api.getCommands = function () {
      return __pi_call("getCommands", {}) || [];
    };

    api.getSettings = function () {
      return __pi_call("getSettings", {}) || {};
    };

    api.setModel = function (model) {
      return Promise.resolve(__pi_call("setModel", { model: model }));
    };

    api.getThinkingLevel = function () {
      return __pi_call("getThinkingLevel", {});
    };

    api.setThinkingLevel = function (level) {
      __pi_call("setThinkingLevel", { level: level });
    };

    function unsupported(name) {
      return function () {
        throw __pi_call_error("pi." + name + " is not supported by the .NET JavaScript extension host yet");
      };
    }

    api.registerProvider = unsupported("registerProvider");
    api.unregisterProvider = unsupported("unregisterProvider");
    api.registerMcpServer = unsupported("registerMcpServer");
    api.unregisterMcpServer = unsupported("unregisterMcpServer");
    api.getMcpServers = unsupported("getMcpServers");
    api.registerVirtualModel = unsupported("registerVirtualModel");
    api.unregisterVirtualModel = unsupported("unregisterVirtualModel");

    // Renderers only change how output is drawn. The host cannot yet marshal a
    // JavaScript component into the terminal render loop, so registration degrades
    // to a warning: the extension keeps its tools and commands, the transcript keeps
    // the default rendering.
    function degradedRenderer(name) {
      return function () {
        __pi_call("host.warn", {
          message: "pi." + name + " is ignored by the .NET JavaScript extension host: the extension loads, "
            + "but its custom rendering is not applied.",
        });
      };
    }

    api.registerMessageRenderer = degradedRenderer("registerMessageRenderer");
    api.registerEntryRenderer = degradedRenderer("registerEntryRenderer");
    api.registerToolRenderer = degradedRenderer("registerToolRenderer");
    api.registerMarkdownTransformer = degradedRenderer("registerMarkdownTransformer");

    return api;
  };
})();
