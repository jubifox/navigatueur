"use strict";
// The zoom each site was left at — the Windows app's SiteZoomRules. A zoom
// belongs to one exact host ("www." aside); only sites that differ from the
// normal size are kept.
const { siteKey } = require("./forcedark");

// Chromium's own steps, the ones Ctrl + wheel goes through.
const STEPS = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5];

/** The next step up or down from `current`, or the last one when there is none left. */
function next(current, larger) {
  return larger ? STEPS.find((s) => s > current + 0.005) || STEPS[STEPS.length - 1] : STEPS.findLast((s) => s < current - 0.005) || STEPS[0];
}

/** A site without an entry gets `fallback`: the normal size, or what another list says (private windows). */
function factorFor(url, sites, fallback = 1) {
  const key = siteKey(url);
  if (!key || !Object.prototype.hasOwnProperty.call(sites, key)) return fallback;
  const factor = Number(sites[key]);
  return factor >= STEPS[0] && factor <= STEPS[STEPS.length - 1] ? factor : fallback;
}

function setForSite(url, factor, sites, fallback = 1) {
  const key = siteKey(url);
  if (!key) return;
  if (factor === fallback) delete sites[key];
  else sites[key] = factor;
}

module.exports = { next, factorFor, setForSite };
