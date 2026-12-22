--!strict
                                      
                                                                                                         
                                                           

local M = {}

local squads                    = {}
local nextId = 1

function M.newUnit(kind                                , x         , z         )      
  local u       = { id = nextId, kind = kind, hp = 100, cell = { x = x, z = z } }
  nextId = nextId + 1
  return u
end

function M.squad(name        )       
  local s = squads[name]
  if s == nil then
    s = { name = name, units = {} }
    squads[name] = s
  end
  return s
end

function M.add(name        , u      )
  local s = M.squad(name)
  table.insert(s.units, u)
  if not s.leader or u.kind == "shaman" then
    s.leader = u
  end
end

local function distance(a      , b      )         
  local dx, dz = a.x - b.x, a.z - b.z
  return math.abs(dx) + math.abs(dz)
end

function M.closest(s       , to      )       
  local best        = nil
  local bestD = math.maxinteger
  for _, u in ipairs(s.units) do
    local d = distance(u.cell, to)
    if d < bestD then
      best, bestD = u, d
    end
  end
  return best
end

function M.report(s       )        
  local parts           = {}
  for i, u in ipairs(s.units) do
    parts[#parts + 1] = string.format("%d:%s(%d)", i, u.kind, u.hp)
  end
  local leader = s.leader
  local head = leader and ("leader " .. leader.id) or "no leader"
  return head .. " " .. table.concat(parts, ",")
end

function M.damage(u      , amount         )         
  u.hp = math.max(0, u.hp - amount)
  if u.target then
    u.target.hp = u.target.hp - 1
  end
  return u.hp == 0
end

local counts                      = {}
for _, s in pairs(squads) do
  for _, u in ipairs(s.units) do
    counts[u.kind] = (counts[u.kind] or 0) + 1
  end
end

local function onTick(tick         , ...     )
  if tick % 10 ~= 0 then return end
  local s = squads["main"]
  if not s then return end
  local u = M.closest(s, { x = 0, z = 0 })
  if u then print(u.id, M.report(s)) end
end

M.onTick = onTick
return M
