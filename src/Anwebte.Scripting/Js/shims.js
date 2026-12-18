// Node-ish modules and Postman sandbox globals, over the C# helpers in __s (removed from the global scope).
(function (g) {
  'use strict';
  var s = g.__s;
  delete g.__s;
  var lib = g.__lib;
  delete g.__lib;

  // ---- crypto.getRandomValues (uuid needs it) ----------------------------------------------------

  // Fills every byte of the array (Uint32Array elements get 32 random bits), at most 65,536 bytes as in browsers.
  function randomInto(arr) {
    if (!arr || !ArrayBuffer.isView(arr)) throw new TypeError('getRandomValues needs a typed array');
    if (arr.byteLength > 65536) { var e = new Error('getRandomValues takes at most 65536 bytes, not ' + arr.byteLength); e.name = 'QuotaExceededError'; throw e; }
    var bytes = new Uint8Array(arr.buffer, arr.byteOffset, arr.byteLength);
    var bin = s.atob(s.randomBytes(bytes.length));
    for (var i = 0; i < bytes.length; i++) bytes[i] = bin.charCodeAt(i);
    return arr;
  }
  g.crypto = {
    getRandomValues: randomInto,
    randomUUID: function () { return lib('uuid').v4(); }
  };

  // ---- atob / btoa --------------------------------------------------------------------------------

  g.atob = function (b64) { return s.atob(String(b64)); };
  g.btoa = function (text) { return s.btoa(String(text)); };

  // ---- Buffer -------------------------------------------------------------------------------------

  function binaryToBytes(bin) { var u = new Uint8Array(bin.length); for (var i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i) & 0xff; return u; }
  function bytesToBinary(u) { var out = ''; for (var i = 0; i < u.length; i += 8192) out += String.fromCharCode.apply(null, Array.prototype.slice.call(u, i, i + 8192)); return out; }
  function norm(enc) { enc = String(enc || 'utf8').toLowerCase(); return enc === 'utf-8' ? 'utf8' : enc === 'binary' ? 'latin1' : enc; }

  function Buffer() { throw new TypeError('use Buffer.from or Buffer.alloc'); }
  Buffer.prototype = Object.create(Uint8Array.prototype);
  Buffer.prototype.constructor = Buffer;
  function wrap(u) { Object.setPrototypeOf(u, Buffer.prototype); return u; }
  Buffer.from = function (v, enc) {
    if (typeof v === 'string') {
      switch (norm(enc)) {
        case 'utf8': return wrap(binaryToBytes(s.utf8ToLatin1(v)));
        case 'base64': case 'base64url': return wrap(binaryToBytes(s.atob(v)));
        case 'hex': var u = new Uint8Array(v.length >> 1); for (var i = 0; i < u.length; i++) u[i] = parseInt(v.substr(i * 2, 2), 16); return wrap(u);
        case 'latin1': case 'ascii': return wrap(binaryToBytes(v));
        default: throw new TypeError('Unknown encoding: ' + enc);
      }
    }
    if (v instanceof ArrayBuffer) return wrap(new Uint8Array(v.slice(0)));
    return wrap(Uint8Array.from(v));
  };
  Buffer.alloc = function (n, fill) { var u = new Uint8Array(n); if (fill !== undefined) u.fill(typeof fill === 'number' ? fill : String(fill).charCodeAt(0)); return wrap(u); };
  Buffer.isBuffer = function (b) { return b instanceof Buffer; };
  Buffer.byteLength = function (v, enc) { return Buffer.from(v, enc).length; };
  Buffer.concat = function (list) {
    var total = list.reduce(function (n, b) { return n + b.length; }, 0), out = new Uint8Array(total), at = 0;
    list.forEach(function (b) { out.set(b, at); at += b.length; });
    return wrap(out);
  };
  Buffer.prototype.toString = function (enc) {
    var bin = bytesToBinary(this);
    switch (norm(enc)) {
      case 'utf8': return s.latin1ToUtf8(bin);
      case 'base64': return s.btoa(bin);
      case 'base64url': return s.btoa(bin).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
      case 'hex': var h = ''; for (var i = 0; i < this.length; i++) h += (this[i] < 16 ? '0' : '') + this[i].toString(16); return h;
      case 'latin1': case 'ascii': return bin;
      default: throw new TypeError('Unknown encoding: ' + enc);
    }
  };
  Buffer.prototype.toJSON = function () { return { type: 'Buffer', data: Array.prototype.slice.call(this) }; };
  Buffer.prototype.equals = function (o) { if (o.length !== this.length) return false; for (var i = 0; i < this.length; i++) if (o[i] !== this[i]) return false; return true; };
  g.Buffer = Buffer;

  // ---- URL, URLSearchParams, url, querystring ------------------------------------------------------

  function dec(x) { try { return decodeURIComponent(String(x).replace(/\+/g, ' ')); } catch (e) { return String(x); } }

  function URLSearchParams(init) {
    this._list = [];
    if (typeof init === 'string') {
      init.replace(/^\?/, '').split('&').forEach(function (p) {
        if (!p) return;
        var eq = p.indexOf('=');
        this._list.push(eq < 0 ? [dec(p), ''] : [dec(p.slice(0, eq)), dec(p.slice(eq + 1))]);
      }, this);
    } else if (init && typeof init === 'object') {
      Object.keys(init).forEach(function (k) { this._list.push([k, String(init[k])]); }, this);
    }
  }
  URLSearchParams.prototype = {
    get: function (k) { var f = this._list.filter(function (p) { return p[0] === k; })[0]; return f ? f[1] : null; },
    getAll: function (k) { return this._list.filter(function (p) { return p[0] === k; }).map(function (p) { return p[1]; }); },
    has: function (k) { return this._list.some(function (p) { return p[0] === k; }); },
    set: function (k, v) { var seen = false; this._list = this._list.filter(function (p) { if (p[0] !== k) return true; if (seen) return false; seen = true; p[1] = String(v); return true; }); if (!seen) this._list.push([k, String(v)]); },
    append: function (k, v) { this._list.push([k, String(v)]); },
    'delete': function (k) { this._list = this._list.filter(function (p) { return p[0] !== k; }); },
    forEach: function (fn) { this._list.forEach(function (p) { fn(p[1], p[0]); }); },
    keys: function () { return this._list.map(function (p) { return p[0]; })[Symbol.iterator](); },
    values: function () { return this._list.map(function (p) { return p[1]; })[Symbol.iterator](); },
    entries: function () { return this._list.map(function (p) { return [p[0], p[1]]; })[Symbol.iterator](); },
    toString: function () { return this._list.map(function (p) { return encodeURIComponent(p[0]) + '=' + encodeURIComponent(p[1]); }).join('&'); }
  };
  URLSearchParams.prototype[Symbol.iterator] = URLSearchParams.prototype.entries;

  function URL(text, base) {
    var p = JSON.parse(s.url(String(text), base === undefined ? null : String(base)));
    for (var k in p) this[k] = p[k];
    this.searchParams = new URLSearchParams(this.search);
  }
  Object.defineProperty(URL.prototype, 'host', { get: function () { return this.hostname + (this.port ? ':' + this.port : ''); } });
  Object.defineProperty(URL.prototype, 'origin', { get: function () { return this.protocol + '//' + this.host; } });
  Object.defineProperty(URL.prototype, 'href', {
    get: function () {
      var q = this.searchParams.toString();
      var auth = this.username ? encodeURIComponent(this.username) + (this.password ? ':' + encodeURIComponent(this.password) : '') + '@' : '';
      return this.protocol + '//' + auth + this.host + this.pathname + (q ? '?' + q : '') + this.hash;
    }
  });
  URL.prototype.toString = function () { return this.href; };
  URL.prototype.toJSON = function () { return this.href; };
  g.URL = URL;
  g.URLSearchParams = URLSearchParams;

  var querystring = {
    parse: function (str, sep, eq) {
      sep = sep || '&'; eq = eq || '=';
      var out = {};
      String(str || '').split(sep).forEach(function (p) {
        if (!p) return;
        var i = p.indexOf(eq), k = dec(i < 0 ? p : p.slice(0, i)), v = i < 0 ? '' : dec(p.slice(i + eq.length));
        if (Object.prototype.hasOwnProperty.call(out, k)) out[k] = [].concat(out[k], v); else out[k] = v;
      });
      return out;
    },
    stringify: function (obj, sep, eq) {
      sep = sep || '&'; eq = eq || '=';
      return Object.keys(obj || {}).map(function (k) {
        var v = obj[k];
        return (Array.isArray(v) ? v : [v]).map(function (x) { return encodeURIComponent(k) + eq + encodeURIComponent(x === undefined || x === null ? '' : String(x)); }).join(sep);
      }).join(sep);
    },
    escape: encodeURIComponent,
    unescape: dec
  };
  querystring.decode = querystring.parse;
  querystring.encode = querystring.stringify;

  var url = {
    URL: URL,
    URLSearchParams: URLSearchParams,
    parse: function (text, parseQuery) {
      var u = new URL(text);
      var search = u.search;
      return {
        protocol: u.protocol, slashes: true, auth: u.username ? u.username + (u.password ? ':' + u.password : '') : null,
        host: u.host, hostname: u.hostname, port: u.port || null, hash: u.hash || null, search: search || null,
        query: parseQuery ? querystring.parse(search.replace(/^\?/, '')) : search.replace(/^\?/, '') || null,
        pathname: u.pathname, path: u.pathname + search, href: String(text)
      };
    },
    format: function (o) {
      if (o instanceof URL) return o.href;
      var q = o.search || (o.query && typeof o.query === 'object' ? '?' + querystring.stringify(o.query) : '');
      return (o.protocol ? o.protocol.replace(/:?$/, ':') + '//' : '') + (o.auth ? o.auth + '@' : '') + (o.host || (o.hostname || '') + (o.port ? ':' + o.port : '')) + (o.pathname || '') + q + (o.hash || '');
    }
  };

  // ---- csv-parse/sync -----------------------------------------------------------------------------

  var csvParse = {
    parse: function (text, options) {
      options = options || {};
      var rows = JSON.parse(s.csv(String(text), options.delimiter ? String(options.delimiter) : ','));
      if (options.trim) rows = rows.map(function (r) { return r.map(function (c) { return c.trim(); }); });
      if (options.skip_empty_lines || options.skipEmptyLines) rows = rows.filter(function (r) { return r.some(function (c) { return c !== ''; }); });
      if (options.from_line > 1) rows = rows.slice(options.from_line - 1);
      if (!options.columns) return rows;
      var names = Array.isArray(options.columns) ? options.columns : typeof options.columns === 'function' ? options.columns(rows[0]) : rows[0];
      var data = Array.isArray(options.columns) ? rows : rows.slice(1);
      return data.map(function (r) { var o = {}; names.forEach(function (n, i) { if (n !== undefined && n !== null && n !== false) o[n] = r[i] === undefined ? '' : r[i]; }); return o; });
    }
  };

  // ---- xml2js and xml2Json ------------------------------------------------------------------------

  function xmlParse(xml, options) { return JSON.parse(s.xml(String(xml), JSON.stringify(options || {}))); }
  function Parser(options) { this.options = options || {}; }
  Parser.prototype.parseString = function (xml, cb) {
    var r, err = null;
    try { r = xmlParse(xml, this.options); } catch (e) { err = e instanceof Error ? e : new Error(String(e)); }
    cb(err, err ? undefined : r);
  };
  Parser.prototype.parseStringPromise = function (xml) {
    var self = this;
    return new Promise(function (resolve, reject) { self.parseString(xml, function (e, r) { if (e) reject(e); else resolve(r); }); });
  };
  var xml2js = {
    Parser: Parser,
    parseString: function (xml, options, cb) { if (typeof options === 'function') { cb = options; options = {}; } new Parser(options).parseString(xml, cb); },
    parseStringPromise: function (xml, options) { return new Parser(options).parseStringPromise(xml); }
  };
  g.xml2Json = function (xml) { return xmlParse(xml, { explicitArray: false, trim: true }); };

  // ---- cheerio ------------------------------------------------------------------------------------

  function load(html) {
    var doc = s.htmlLoad(String(html));
    function node(id) { var n = JSON.parse(s.htmlNode(id)); n.__id = id; return n; }
    function Sel(ids) {
      this._ids = ids;
      this.length = ids.length;
      // One host call for all nodes (a page can have tens of thousands).
      var nodes = ids.length ? JSON.parse(s.htmlNodes(JSON.stringify(ids))) : [];
      for (var i = 0; i < nodes.length; i++) { nodes[i].__id = ids[i]; this[i] = nodes[i]; }
    }
    Sel.prototype = {
      text: function () { return s.htmlText(JSON.stringify(this._ids)); },
      html: function () { return this._ids.length ? s.htmlInner(this._ids[0]) : null; },
      attr: function (name, value) {
        if (value !== undefined) { this._ids.forEach(function (id) { s.htmlSetAttr(id, name, String(value)); }); return this; }
        if (!this.length) return undefined;
        if (name === undefined) return this[0].attribs;
        var v = this[0].attribs[name];
        return v === undefined ? undefined : v;
      },
      val: function () { return this.attr('value'); },
      data: function (k) { return this.attr('data-' + k); },
      hasClass: function (c) { return this._ids.some(function (id) { return (' ' + (node(id).attribs['class'] || '') + ' ').indexOf(' ' + c + ' ') >= 0; }); },
      find: function (sel) { return new Sel(JSON.parse(s.htmlSelect(JSON.stringify(this._ids), sel))); },
      children: function (sel) { return new Sel(JSON.parse(s.htmlChildren(JSON.stringify(this._ids), sel || ''))); },
      parent: function () { return new Sel(JSON.parse(s.htmlParent(JSON.stringify(this._ids)))); },
      eq: function (i) { i = i < 0 ? this.length + i : i; return new Sel(this._ids[i] === undefined ? [] : [this._ids[i]]); },
      first: function () { return this.eq(0); },
      last: function () { return this.eq(-1); },
      get: function (i) { var all = []; for (var j = 0; j < this.length; j++) all.push(this[j]); return i === undefined ? all : all[i < 0 ? all.length + i : i]; },
      toArray: function () { return this.get(); },
      is: function (sel) { return this._ids.some(function (id) { return s.htmlMatches(id, sel); }); },
      filter: function (f) {
        var self = this;
        return new Sel(this._ids.filter(function (id, i) { return typeof f === 'function' ? f.call(self[i], i, self[i]) : s.htmlMatches(id, f); }));
      },
      each: function (fn) { for (var i = 0; i < this.length; i++) if (fn.call(this[i], i, this[i]) === false) break; return this; },
      map: function (fn) {
        var out = [];
        for (var i = 0; i < this.length; i++) { var r = fn.call(this[i], i, this[i]); if (r !== null && r !== undefined) out = out.concat(r); }
        return { length: out.length, get: function (j) { return j === undefined ? out.slice() : out[j]; }, toArray: function () { return out.slice(); }, join: function (x) { return out.join(x); } };
      }
    };
    var $ = function (sel, ctx) {
      if (sel instanceof Sel) return sel;
      if (sel && sel.__id !== undefined) return new Sel([sel.__id]);
      var scope = ctx instanceof Sel ? ctx._ids : [doc];
      return new Sel(JSON.parse(s.htmlSelect(JSON.stringify(scope), String(sel))));
    };
    $.html = function (sel) { return sel ? $(sel).html() : s.htmlOuter(doc); };
    $.text = function () { return s.htmlText(JSON.stringify([doc])); };
    $.root = function () { return new Sel([doc]); };
    return $;
  }
  var cheerio = { load: load };

  // ---- require and lazy sandbox globals -----------------------------------------------------------

  var shims = { buffer: { Buffer: Buffer }, url: url, querystring: querystring, 'csv-parse/sync': csvParse, xml2js: xml2js, cheerio: cheerio,
    atob: g.atob, btoa: g.btoa, crypto: g.crypto };
  g.require = function (name) {
    name = String(name);
    if (Object.prototype.hasOwnProperty.call(shims, name)) return shims[name];
    var m = lib(name);
    return name === 'ajv' && m && typeof m['default'] === 'function' ? m['default'] : m;
  };
  // Loads on first use, then becomes a plain property. While loading it reads as undefined: lodash looks at
  // the global _ as it starts (for noConflict), which would otherwise load lodash again, forever.
  function lazy(name, get) {
    Object.defineProperty(g, name, {
      configurable: true, enumerable: false,
      get: function () {
        Object.defineProperty(g, name, { value: undefined, writable: true, configurable: true, enumerable: false });
        var v = get();
        Object.defineProperty(g, name, { value: v, writable: true, configurable: true, enumerable: false });
        return v;
      }
    });
  }
  lazy('_', function () { return g.require('lodash'); });
  lazy('CryptoJS', function () { return g.require('crypto-js'); });
  lazy('tv4', function () { return g.require('tv4'); });
  lazy('cheerio', function () { return cheerio; });

  // pm.require: the workspace's own modules (packages/<name>.js), CommonJS style, cached per script run.
  var packages = {};
  if (g.pm) {
    g.pm.require = function (name) {
      name = String(name);
      var key = name.replace(/^@[^/]+\//, '');
      if (packages[key]) return packages[key].exports;
      var src = s.pkg(name);
      var module = { exports: {} };
      packages[key] = module;
      new Function('module', 'exports', 'require', src)(module, module.exports, g.require);
      return module.exports;
    };
  }
})(this);
