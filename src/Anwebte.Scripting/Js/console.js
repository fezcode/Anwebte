(function (g) {
  function show(a) {
    if (typeof a === 'string') return a;
    if (a === undefined) return 'undefined';
    if (a === null) return 'null';
    if (a instanceof Error) return (a.name || 'Error') + ': ' + a.message;
    if (typeof a === 'function') return '[Function' + (a.name ? ': ' + a.name : '') + ']';
    if (typeof a === 'object') {
      try {
        var seen = [];
        return JSON.stringify(a, function (k, v) {
          if (typeof v === 'object' && v !== null) { if (seen.indexOf(v) >= 0) return '[Circular]'; seen.push(v); }
          if (typeof v === 'bigint') return v.toString();
          return v;
        });
      } catch (e) { return String(a); }
    }
    return String(a);
  }
  function line(args) { return Array.prototype.map.call(args, show).join(' '); }
  var host = g.__console;
  g.console = {
    log: function () { host('log', line(arguments)); },
    info: function () { host('info', line(arguments)); },
    warn: function () { host('warn', line(arguments)); },
    error: function () { host('error', line(arguments)); },
    debug: function () { host('log', line(arguments)); },
    trace: function () { host('log', line(arguments)); }
  };
  g.require = function (name) { throw new Error(name + ' is not available in ANWEBTE scripts'); };
  delete g.__console;
})(this);
