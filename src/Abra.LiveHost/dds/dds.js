/**
 * dds.js -- JavaScript wrapper for the DDS WebAssembly solver.
 *
 * Pairs with the Emscripten module built by //wasm:dds_solver_wasm
 * (bazel-bin/wasm/dds_solver.js, deployed as out.js). That module exports the
 * C functions `solve` and `generateDDTable`; this file wraps them in a small,
 * convenient JS API and attaches it to `window`.
 *
 * Load order (synchronous; the module is built SINGLE_FILE + no async compile):
 *
 *   <script>var Module = {};</script>
 *   <script src="out.js"></script>   // the dds_solver.js build
 *   <script src="dds.js"></script>   // this file
 *
 * Then call window.SolveBoard(...) / window.calcDDTable(...).
 *
 * Suit/strain chars: S H D C N (NT). Ranks: 2-9, T, J, Q, K, A.
 */
(function () {
  'use strict';

  // const char* solve(const char* board, const char* trump, int nPlays, int* playsPtr)
  var _solve = Module.cwrap('solve', 'string',
                            ['string', 'string', 'number', 'number']);
  // const char* generateDDTable(const char* board)
  var _generateDDTable = Module.cwrap('generateDDTable', 'string', ['string']);

  var SUITS = { S: 0, H: 1, D: 2, C: 3 };
  var RANKS = {
    '2': 2, '3': 3, '4': 4, '5': 5, '6': 6, '7': 7, '8': 8, '9': 9,
    T: 10, J: 11, Q: 12, K: 13, A: 14
  };

  // Pack the current trick's played cards into wasm heap as nPlays pairs of
  // int32 {suit, rank}, 8 bytes per card. Caller owns the returned pointer.
  function packPlays(plays) {
    var buf = Module._malloc(8 * Math.max(1, plays.length));
    for (var i = 0; i < plays.length; i++) {
      var p = plays[i];                 // 2-char card, rank first e.g. "5D"
      if (!p || p.length !== 2) {
        Module._free(buf);
        throw new Error('Invalid play: ' + p);
      }
      Module.setValue(buf + i * 8, SUITS[p[1]], 'i32');       // suit
      Module.setValue(buf + i * 8 + 4, RANKS[p[0]], 'i32');   // rank
    }
    return buf;
  }

  /**
   * Double-dummy analysis of the next play.
   *
   * @param {string} board  PBN deal; the first character is the leader of the
   *                        current trick, e.g. "N:AKQJ.T98.76.432 ...".
   * @param {string} trump  'S' | 'H' | 'D' | 'C' | 'N'.
   * @param {string[]} plays  Cards already played to the current trick (0-3),
   *                          each "RS" (rank then suit), e.g. ['5D','2D','QD'].
   * @returns {{player:string, tricks:{ns:number,ew:number},
   *           plays:Array<{suit:string,rank:string,equals:string[],score:number}>}}
   */
  function SolveBoard(board, trump, plays) {
    plays = plays || [];
    var ptr = packPlays(plays);
    try {
      return JSON.parse(_solve(board, trump, plays.length, ptr));
    } finally {
      Module._free(ptr);
    }
  }

  /**
   * Double-dummy trick table for a deal.
   *
   * @param {string} board  PBN deal string.
   * @returns {Object<string,Object<string,number>>}  strain -> declarer -> tricks,
   *          e.g. {"S":{"N":5,"E":8,"S":5,"W":8}, ... , "N":{...}}. Cached per board.
   */
  function calcDDTable(board) {
    var cached = calcDDTable.cache[board];
    if (cached) return cached;
    var v = JSON.parse(_generateDDTable(board));
    calcDDTable.cache[board] = v;
    return v;
  }
  calcDDTable.cache = {};

  window.SolveBoard = SolveBoard;
  window.calcDDTable = calcDDTable;
})();
