import { Badge } from "@/components/ui/badge";

// A backend az OrderStatus enumot névként vagy számként is küldheti
// (a sorrend egyezik a backend enumjával: Completed = 0, Cancelled = 1)
const STATUS_NAMES = ["Completed", "Cancelled"];

const toneFor = (name) => {
    switch ((name || "").toLowerCase()) {
        case "completed":
            return "success";
        case "cancelled":
            return "danger";
        default:
            return "muted";
    }
};

const OrderStatusBadge = ({ status, className }) => {
    const name = typeof status === "number" ? STATUS_NAMES[status] ?? String(status) : status;
    return (
        <Badge variant={toneFor(name)} className={className}>
            {name}
        </Badge>
    );
};

export default OrderStatusBadge;
