import type { CursorPage } from './cursor-page';
import type { Delivery } from './delivery';
import type { NoticeDeliverySummary } from './notice-delivery-summary';
export interface NoticeDeliveryPage extends CursorPage<Delivery> {
  summary: NoticeDeliverySummary | null;
}
