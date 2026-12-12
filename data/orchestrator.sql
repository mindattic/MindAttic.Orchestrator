-- MindAttic.Orchestrator shared tables dump (a mesh's organization tables and membership; each machine's own tables aren't committed in a mesh).

-- members
INSERT INTO members (email, name, role, tier, status, joined_at, updated_at, alias) VALUES ('api-key@mindattic.vault', 'API key', 'member', 'standard', 'active', 1794878226.8228636, 1794878226.8228636, NULL);
INSERT INTO members (email, name, role, tier, status, joined_at, updated_at, alias) VALUES ('ohleo199@mindattic.com', 'Erin', 'member', 'premium', 'active', 1792771886.302, 1795632599.6453776, 'Erin');
INSERT INTO members (email, name, role, tier, status, joined_at, updated_at, alias) VALUES ('pdftransferjr@mindattic.com', 'Jordan', 'admin', 'premium', 'active', 1792771887.249, 1795632597.5988386, 'Jordan');
INSERT INTO members (email, name, role, tier, status, joined_at, updated_at, alias) VALUES ('ryandebraal@gmail.com', 'Ryan', 'admin', 'premium', 'active', 1795633340.487, 1795662472.8669937, 'Ultra');
INSERT INTO members (email, name, role, tier, status, joined_at, updated_at, alias) VALUES ('ryandebraal@mindattic.com', 'Ryan', 'primary-owner', 'premium', 'active', 1792771885.463, 1797085627.0385191, 'Ryan');
INSERT INTO members (email, name, role, tier, status, joined_at, updated_at, alias) VALUES ('shampoo1232@mindattic.com', 'Amy', 'member', 'premium', 'active', 1792771885.882, 1795632595.8876479, 'Amy');

-- organizations

-- org_members
INSERT INTO org_members (provider, login, org_id, person, added_utc) VALUES ('Claude', 'api-key@mindattic.vault', 'default', 'API key', '2026-11-17T01:17:06.9201469Z');

-- mesh_members
INSERT INTO mesh_members (machine, protocol, version, key_fingerprint, joined) VALUES ('omni', 2, '1.0.0.0', NULL, '2026-12-04T18:49:29.9329253');
INSERT INTO mesh_members (machine, protocol, version, key_fingerprint, joined) VALUES ('snowcrash', 2, '1.0.0.0', NULL, '2026-12-03T05:04:26.5219585');

-- agents
