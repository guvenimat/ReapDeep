import { ReapDeep } from '../dist/index.js'

const tag = process.argv[2] ?? 'sample'
const client = new ReapDeep({
  serverKey: process.env.ReapDeep__ServerKey,
  ingestionUrl: process.env.ReapDeep__IngestionUrl ?? 'http://localhost:8000',
  recommenderUrl: process.env.ReapDeep__RecommenderUrl ?? 'http://localhost:8002',
  onError: (error) => console.error(`reapdeep: ${error instanceof Error ? error.message : String(error)}`),
})

try {
  await client.loadFlags()
  const start = Date.now() - 60 * 24 * 60 * 60 * 1000
  const orders = Array.from({ length: 120 }, (_, index) => ({
    event: 'order_completed',
    distinctId: `customer-${tag}-${index % 40}`,
    properties: { tag, amount: 10 + index, channel: 'phone' },
    timestamp: new Date(start + index * 60 * 1000),
  }))
  const imported = await client.importEvents(orders)
  const customer = `customer-${tag}-1`
  const plan = { plan: 'pro' }
  client.identify(customer, `anon-${tag}`, plan)
  const enabled = client.isEnabled(`srv-${tag}`, customer, plan)
  client.capture('checkout_started', customer, { tag, new_checkout: enabled })
  await client.flush()
  console.log(JSON.stringify({
    imported: imported.accepted,
    rejected: imported.rejected,
    flags_loaded: client.flagsLoaded,
    flag_enabled: enabled,
  }))
} finally {
  await client.shutdown()
}
