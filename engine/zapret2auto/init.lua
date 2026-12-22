-- Zapret2 Auto: use a fresh, randomized SNI for the engine's default fake TLS hello.
-- Loaded only after the official zapret-lib.lua and zapret-antidpi.lua scripts.
fake_default_tls = tls_mod(fake_default_tls, 'rnd,rndsni')
