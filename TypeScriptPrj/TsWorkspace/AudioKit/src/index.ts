export * from "./types.js";
export { createAudioKit, assertVoices } from "./kit.js";
export { makeImpulse, makeNoiseBuffer } from "./impulse.js";
export { bedLayer, noiseLayer, toneLayer } from "./render.js";
export { createClipChannel } from "./clip.js";
export type { ClipChannel } from "./clip.js";
export { createSpatialSource, distanceGain } from "./spatial.js";
export { createMusicPlayer } from "./music.js";
export { createMusicStateMachine, MUSIC_STATE_DEFAULTS } from "./musicState.js";
export { createMixGraph, MIX_DEFAULTS } from "./mix.js";
export type { MixGraph } from "./mix.js";
export { createMusicDucker } from "./duck.js";
export type { MusicDucker } from "./duck.js";
export { VoiceBudget, createVoiceBudget, voicePositionAt, VOICE_BUDGET_DEFAULTS } from "./voiceBudget.js";
export type {
  VoiceBudgetOptions,
  VoiceBudgetStats,
  VoiceDecision,
  VoiceDenyReason,
  VoicePosition,
  VoiceRequest,
  VoiceSlot,
  VirtualVoice,
  PreemptedVoice,
  PromotedVoice,
} from "./voiceBudget.js";
