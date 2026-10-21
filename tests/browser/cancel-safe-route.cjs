// A cancelled navigation can finish an intercepted request before its fixture response arrives.
// Preserve assertion/transport failures; ignore only Playwright's completed-route lifecycle error.
module.exports = handler => async route => {
  try { await handler(route); }
  catch (error) {
    if (!String(error.message).includes('Route is already handled!')) throw error;
  }
};
