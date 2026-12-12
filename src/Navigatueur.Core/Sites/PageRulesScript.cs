using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Navigatueur.Core.Sites;

/// <summary>
/// The script that applies the ad lists' page rules: hiding elements, and
/// pinning properties (uBO's "set" scriptlet).
///
/// The engine runs it in every document, every iframe included, so what it
/// does on a site without rules matters most. The tables are plain text, one
/// "host⇥[rules]" line per site, searched for the current host's line only:
/// writing them as JavaScript objects made the engine build all ten thousand
/// entries each time, to read one at most.
/// </summary>
public static class PageRulesScript
{
    /// <summary>The script isn't put inside HTML: no need for the default escaping of quotes, &lt;, &gt;… as \uXXXX, which made it a third bigger.</summary>
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="hide">Host to the selectors of the elements to hide.</param>
    /// <param name="set">Host to its [property chain, value] pairs.</param>
    /// <returns>An empty string when there are no rules at all.</returns>
    public static string Build(IReadOnlyDictionary<string, List<string>> hide, IReadOnlyDictionary<string, List<string[]>> set)
    {
        if (hide.Count == 0 && set.Count == 0)
        {
            return string.Empty;
        }

        return $$"""
        (function() {
          var hideRules = {{Table(hide)}};
          var setRules = {{Table(set)}};
          var rulesOf = function(table, host) {
            var start = table.indexOf('\n' + host + '\t');
            if (start < 0) return [];
            start += host.length + 2;
            return JSON.parse(table.slice(start, table.indexOf('\n', start)));
          };
          var host = location.hostname;
          var selectors = [];
          var setters = [];
          while (host) {
            selectors = selectors.concat(rulesOf(hideRules, host));
            setters = setters.concat(rulesOf(setRules, host));
            var dot = host.indexOf('.');
            if (dot < 0) break;
            host = host.slice(dot + 1);
          }

          if (selectors.length > 0) {
            var css = selectors.map(function(s) { return s + '{display:none!important}'; }).join('\n');
            function injectCss() {
              try {
                var style = document.createElement('style');
                style.textContent = css;
                (document.head || document.documentElement).appendChild(style);
              } catch (e) {}
            }
            injectCss();
            document.addEventListener('DOMContentLoaded', injectCss);
          }

          if (setters.length > 0) {
            var parseValue = function(raw) {
              if (raw === 'undefined') return undefined;
              if (raw === 'false') return false;
              if (raw === 'true') return true;
              if (raw === 'null') return null;
              if (raw === "''" || raw === '""' || raw === '') return '';
              if (raw === 'noopFunc') return function() {};
              if (raw === 'trueFunc') return function() { return true; };
              if (raw === 'falseFunc') return function() { return false; };
              if (/^-?\d+$/.test(raw)) return parseInt(raw, 10);
              if (raw.length > 1 && (raw[0] === "'" || raw[0] === '"') && raw[raw.length - 1] === raw[0]) {
                return raw.slice(1, -1);
              }
              return undefined;
            };
            // Faithful (simplified) port of uBO's set-constant scriptlet: traps a
            // property chain so it always reads back a fixed value, no matter what
            // the page's own script assigns — e.g. neutralizes
            // ytInitialPlayerResponse.adPlacements before YouTube's player reads it.
            var trapChain = function(owner, chain, value) {
              var pos = chain.indexOf('.');
              if (pos === -1) {
                try {
                  Object.defineProperty(owner, chain, {
                    configurable: true,
                    get: function() { return value; },
                    set: function() {},
                  });
                } catch (e) {}
                return;
              }
              var prop = chain.slice(0, pos);
              var rest = chain.slice(pos + 1);
              var v = owner[prop];
              if (v && typeof v === 'object') {
                trapChain(v, rest, value);
                return;
              }
              try {
                Object.defineProperty(owner, prop, {
                  configurable: true,
                  get: function() { return v; },
                  set: function(a) {
                    v = a;
                    if (a && typeof a === 'object') trapChain(a, rest, value);
                  },
                });
              } catch (e) {}
            };
            for (var i = 0; i < setters.length; i++) {
              try {
                trapChain(window, setters[i][0], parseValue(setters[i][1]));
              } catch (e) {}
            }
          }
        })();
        """;
    }

    /// <summary>"\nhost\t[…]\nhost\t[…]\n", itself written as a JavaScript string. JSON escapes line breaks and tabs, so they can only be separators.</summary>
    private static string Table<T>(IReadOnlyDictionary<string, T> rules)
    {
        var table = new StringBuilder("\n");
        foreach (var (host, value) in rules)
        {
            table.Append(host.ToLowerInvariant()).Append('\t').Append(JsonSerializer.Serialize(value, Json)).Append('\n');
        }

        return JsonSerializer.Serialize(table.ToString(), Json);
    }
}
